using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using NpgsqlTypes;
using Pencil2.Server.DirectorLicensing;
using Xunit;

namespace Pencil2.Server.Tests.DirectorLicensing;

/// <summary>
/// Stage 16 beneficiaries dashboard (implementation plan P16, acceptance
/// case V20). Scenario: institution A (two cycles) archived with a
/// successor's trial running over it, institution B (one cycle) active on a
/// grant, institution C registered only with an archive expiring just past
/// the seven-day boundary, plus a pending registration request for a fourth
/// code that must never become a row. All data is synthetic, in a disposable
/// PostgreSQL 19 database; the query layer reads only the shared
/// <c>director.*</c> registry tables and never a school database.
/// </summary>
public sealed class DirectorLicenseBeneficiariesTests
{
    private static readonly DateTimeOffset Now0 = new(2026, 12, 15, 10, 0, 0, TimeSpan.Zero);
    private static readonly Guid TenantA = Guid.Parse("aaaaaaaa-0000-0000-0000-00000000000a");
    private static readonly Guid TenantB = Guid.Parse("bbbbbbbb-0000-0000-0000-00000000000b");
    private static readonly Guid TenantC = Guid.Parse("cccccccc-0000-0000-0000-00000000000c");
    private static readonly Guid DirectorA1 = Guid.Parse("a1111111-0000-0000-0000-0000000000a1");
    private static readonly Guid DirectorA2 = Guid.Parse("a2222222-0000-0000-0000-0000000000a2");
    private static readonly JsonSerializerOptions WebJsonOptions = new(JsonSerializerDefaults.Web);

    private static BeneficiariesFilter Filter(
        string? q = null,
        string? academy = null,
        string? directorate = null,
        string? commune = null,
        string? cycle = null,
        string? activity = null,
        string? archiveStatus = null,
        string? licenseKind = null,
        string? page = null,
        string? pageSize = null) =>
        BeneficiariesFilter.Parse(q, academy, directorate, commune, cycle, activity, archiveStatus, licenseKind, page, pageSize);

    [Fact]
    public void V20FilterParsingNormalizesClampsAndRejectsUnknownValues()
    {
        BeneficiariesFilter defaults = Filter();
        Assert.Equal(1, defaults.Page);
        Assert.Equal(BeneficiariesFilter.DefaultPageSize, defaults.PageSize);
        Assert.Null(defaults.Activity);

        BeneficiariesFilter parsed = Filter(q: "  SIM-A ", activity: "TRIAL", page: "0", pageSize: "500");
        Assert.Equal("SIM-A", parsed.Search);
        Assert.Equal(BeneficiariesActivity.Trial, parsed.Activity);
        Assert.Equal(1, parsed.Page);
        Assert.Equal(BeneficiariesFilter.MaxPageSize, parsed.PageSize);

        BeneficiariesFilter registered = Filter(activity: "registered");
        Assert.Null(registered.Activity);

        BeneficiariesFilterException badActivity =
            Assert.Throws<BeneficiariesFilterException>(() => Filter(activity: "bogus"));
        Assert.Equal("activity", badActivity.Field);

        BeneficiariesFilterException badArchive =
            Assert.Throws<BeneficiariesFilterException>(() => Filter(archiveStatus: "sealed"));
        Assert.Equal("archiveStatus", badArchive.Field);

        BeneficiariesFilterException badLicense =
            Assert.Throws<BeneficiariesFilterException>(() => Filter(licenseKind: "Trial"));
        Assert.Equal("licenseKind", badLicense.Field);

        BeneficiariesFilterException badPage =
            Assert.Throws<BeneficiariesFilterException>(() => Filter(page: "two"));
        Assert.Equal("page", badPage.Field);
    }

    [Fact]
    public void V20SearchPatternEscapesLikeWildcardsAndStaysAParameter()
    {
        Assert.Equal("%SIM-A001%", BeneficiariesQueryService.EscapeLikePattern("SIM-A001"));
        Assert.Equal("%100\\%\\_\\\\%", BeneficiariesQueryService.EscapeLikePattern("100%_\\"));

        (string sql, IReadOnlyList<NpgsqlParameter> parameters) =
            BeneficiariesQueryService.BuildListQuery(Filter(q: "x%' or 1=1 --"), Now0);
        Assert.Contains("@search", sql, StringComparison.Ordinal);
        Assert.Contains("escape '\\'", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("or 1=1", sql, StringComparison.Ordinal);
        NpgsqlParameter search = Assert.Single(parameters, p => p.ParameterName == "search");
        Assert.Equal("%x\\%' or 1=1 --%", search.Value);

        string where = BeneficiariesQueryService.BuildWhere(
            Filter(academy: BeneficiariesFilter.UnsetValue), Now0, out List<NpgsqlParameter> unsetParameters);
        Assert.Contains("sp.academy is null", where, StringComparison.Ordinal);
        Assert.DoesNotContain(unsetParameters, p => p.ParameterName == "academy");
    }

    [Fact]
    public void V20GeneratedSqlReadsOnlySharedDirectorTablesAndSelectsNoForbiddenColumns()
    {
        BeneficiariesFilter filter = Filter(
            q: "SIM", academy: "جهة", cycle: "ابتدائي", activity: "archived",
            archiveStatus: "Sealed", licenseKind: "Paid");
        (string listSql, _) = BeneficiariesQueryService.BuildListQuery(filter, Now0);
        (string countsSql, _) = BeneficiariesQueryService.BuildCountsQuery(filter, Now0);
        (string countSql, _) = BeneficiariesQueryService.BuildCountQuery(filter, Now0);
        (string detailSql, _) = BeneficiariesQueryService.BuildDetailRowQuery(TenantA, Now0);

        foreach (string sql in new[] { listSql, countsSql, countSql, detailSql })
        {
            foreach (Match table in Regex.Matches(sql, @"\b(?:from|join)\s+([a-z_]+)\.", RegexOptions.IgnoreCase))
            {
                Assert.Equal("director", table.Groups[1].Value.ToLowerInvariant());
            }

            Assert.DoesNotContain("local_user_id", sql, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("payment_ref", sql, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("manifest_ref", sql, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("contact", sql, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("director.school_profiles", sql, StringComparison.Ordinal);
        }

        Assert.Contains("director.license_ledger", listSql, StringComparison.Ordinal);
        Assert.Contains("director.trials", listSql, StringComparison.Ordinal);
        Assert.Contains("director.archives", listSql, StringComparison.Ordinal);
        Assert.Contains("director.licenses", listSql, StringComparison.Ordinal);

        BeneficiariesFilter cyclesFilter = Filter(q: "SIM", academy: "جهة", cycle: "ابتدائي", licenseKind: "Paid");
        (string cyclesSql, _) = BeneficiariesQueryService.BuildCyclesQuery(cyclesFilter, Now0);
        string secondBranch = cyclesSql[(cyclesSql.IndexOf("union all", StringComparison.Ordinal))..];
        int filteredWhereCount = Regex.Count(secondBranch, @"\bwhere\b", RegexOptions.IgnoreCase);
        Assert.Equal(1, filteredWhereCount);
        (string cyclesSqlUnfiltered, _) = BeneficiariesQueryService.BuildCyclesQuery(Filter(), Now0);
        string unfilteredBranch = cyclesSqlUnfiltered[(cyclesSqlUnfiltered.IndexOf("union all", StringComparison.Ordinal))..];
        int unfilteredWhereCount = Regex.Count(unfilteredBranch, @"\bwhere\b", RegexOptions.IgnoreCase);
        Assert.Equal(1, unfilteredWhereCount);
    }

    [Fact]
    public void V20ArchiveDaysRemainingBoundaries()
    {
        Assert.Null(BeneficiariesQueryService.ArchiveDaysRemaining(null, Now0));
        Assert.Equal(0, BeneficiariesQueryService.ArchiveDaysRemaining(Now0, Now0));
        Assert.Equal(0, BeneficiariesQueryService.ArchiveDaysRemaining(Now0.AddDays(-3), Now0));
        Assert.Equal(1, BeneficiariesQueryService.ArchiveDaysRemaining(Now0.AddSeconds(1), Now0));
        Assert.Equal(7, BeneficiariesQueryService.ArchiveDaysRemaining(Now0.AddDays(7), Now0));
        Assert.Equal(7, BeneficiariesQueryService.ArchiveDaysRemaining(Now0.AddDays(7).AddSeconds(-1), Now0));
        Assert.Equal(8, BeneficiariesQueryService.ArchiveDaysRemaining(Now0.AddDays(7).AddSeconds(1), Now0));
    }

    [Fact]
    public void V20ActivityStatusDerivationKeepsArchiveIndependent()
    {
        Assert.Equal("Active", BeneficiaryActivityStatus.Derive(active: true, trial: true));
        Assert.Equal("Active", BeneficiaryActivityStatus.Derive(active: true, trial: false));
        Assert.Equal("Trial", BeneficiaryActivityStatus.Derive(active: false, trial: true));
        Assert.Equal("Registered", BeneficiaryActivityStatus.Derive(active: false, trial: false));
    }

    [PostgreSql19Fact]
    public async Task V20SummaryRowsAndUniqueCounting()
    {
        await using BeneficiariesTestDb db = await BeneficiariesTestDb.CreateAsync(Now0);

        BeneficiariesSummaryResponse summary = await db.Service.SummaryAsync(Filter(), default);
        Assert.Equal(3, summary.Registered);
        Assert.Equal(2, summary.Benefited);
        Assert.Equal(1, summary.Active);
        Assert.Equal(1, summary.Trial);
        Assert.Equal(2, summary.Archived);
        Assert.Equal(1, summary.ExpiringWithin7Days);
        Assert.Equal(Now0, summary.GeneratedAtUtc);

        BeneficiariesListResponse list = await db.Service.ListAsync(Filter(), default);
        Assert.Equal(3, list.Total);
        Assert.Equal(3, list.Items.Count);
        Assert.Equal(3, list.Items.Select(i => i.TenantId).Distinct().Count());

        BeneficiaryRowResponse a = Assert.Single(list.Items, i => i.TenantId == TenantA);
        Assert.Equal(2, a.Cycles.Count);
        Assert.True(a.Benefited);
        Assert.False(a.Active);
        Assert.True(a.Trial);
        Assert.True(a.Archived);
        Assert.True(a.ExpiringWithin7Days);
        Assert.Equal("Trial", a.ActivityStatus);
        Assert.Equal("Sealed", a.ArchiveStatus);
        Assert.Equal(7, a.ArchiveDaysRemaining);
        Assert.Equal(Now0.AddDays(-100), a.FirstBenefitAtUtc);
        Assert.Equal(Now0.AddDays(-2), a.LastBenefitAtUtc);
        Assert.Null(a.CurrentLicenseKind);

        BeneficiaryRowResponse b = Assert.Single(list.Items, i => i.TenantId == TenantB);
        Assert.True(b.Active);
        Assert.Equal("Active", b.ActivityStatus);
        Assert.Equal("Grant", b.CurrentLicenseKind);
        Assert.False(b.Archived);
        Assert.Null(b.ArchiveStatus);
        Assert.Null(b.ArchiveDaysRemaining);

        BeneficiaryRowResponse c = Assert.Single(list.Items, i => i.TenantId == TenantC);
        Assert.False(c.Benefited);
        Assert.Equal("Registered", c.ActivityStatus);
        Assert.Null(c.Academy);
        Assert.False(c.ExpiringWithin7Days);

        // The pending registration request for a fourth code is not a row.
        BeneficiariesListResponse search4 = await db.Service.ListAsync(Filter(q: "SIM-D004"), default);
        Assert.Equal(0, search4.Total);
    }

    [PostgreSql19Fact]
    public async Task V20GeographyCycleAndCardFiltersRecalculateTogether()
    {
        await using BeneficiariesTestDb db = await BeneficiariesTestDb.CreateAsync(Now0);

        BeneficiariesSummaryResponse all = await db.Service.SummaryAsync(Filter(), default);
        Assert.Equal(3, all.Academies.Count); // two named academies plus the unset bucket
        Assert.Contains(all.Academies, x => x.Academy == null && x.Count == 1);
        Assert.Contains(all.Cycles, x => x.Cycle == "ابتدائي" && x.Count == 1);
        Assert.Contains(all.Cycles, x => x.Cycle == null && x.Count == 1);
        Assert.Contains(all.Directorates, x => x.Academy != null && x.Count == 1);

        BeneficiariesFilter byAcademy = Filter(academy: "جهة الرباط - سلا - القنيطرة");
        BeneficiariesSummaryResponse filtered = await db.Service.SummaryAsync(byAcademy, default);
        Assert.Equal(1, filtered.Registered);
        Assert.Equal(1, filtered.Benefited);
        Assert.Equal(1, filtered.Active);
        Assert.Equal(0, filtered.Archived);
        BeneficiariesListResponse byAcademyList = await db.Service.ListAsync(byAcademy, default);
        Assert.Equal(TenantB, Assert.Single(byAcademyList.Items).TenantId);

        BeneficiariesListResponse unspecified = await db.Service.ListAsync(
            Filter(academy: BeneficiariesFilter.UnsetValue), default);
        Assert.Equal(TenantC, Assert.Single(unspecified.Items).TenantId);

        BeneficiariesListResponse byCycle = await db.Service.ListAsync(Filter(cycle: "ابتدائي"), default);
        Assert.Equal(TenantA, Assert.Single(byCycle.Items).TenantId);

        BeneficiariesListResponse byTrial = await db.Service.ListAsync(Filter(activity: "trial"), default);
        Assert.Equal(TenantA, Assert.Single(byTrial.Items).TenantId);

        BeneficiariesListResponse byArchived = await db.Service.ListAsync(Filter(activity: "archived"), default);
        Assert.Equal(2, byArchived.Total);

        BeneficiariesListResponse byGrant = await db.Service.ListAsync(
            Filter(activity: "active", licenseKind: "Grant"), default);
        Assert.Equal(TenantB, Assert.Single(byGrant.Items).TenantId);

        BeneficiariesListResponse byPaidActive = await db.Service.ListAsync(
            Filter(activity: "active", licenseKind: "Paid"), default);
        Assert.Equal(0, byPaidActive.Total);

        BeneficiariesListResponse byArchive = await db.Service.ListAsync(Filter(archiveStatus: "Sealed"), default);
        Assert.Equal(TenantA, Assert.Single(byArchive.Items).TenantId);

        BeneficiariesListResponse bySearch = await db.Service.ListAsync(Filter(q: "sim-a001"), default);
        Assert.Equal(TenantA, Assert.Single(bySearch.Items).TenantId);
    }

    [PostgreSql19Fact]
    public async Task V20SevenDayCounterBoundaryAndDeletionKeepsTheCard()
    {
        await using BeneficiariesTestDb db = await BeneficiariesTestDb.CreateAsync(Now0);
        DateTimeOffset purgeA = Now0.AddDays(7);

        BeneficiariesSummaryResponse atStart = await db.Service.SummaryAsync(Filter(), default);
        Assert.Equal(1, atStart.ExpiringWithin7Days);

        db.Clock.SetUtcNow(purgeA.AddSeconds(-1));
        BeneficiariesSummaryResponse justBefore = await db.Service.SummaryAsync(Filter(), default);
        Assert.Equal(2, justBefore.ExpiringWithin7Days); // C expires one second after A

        db.Clock.SetUtcNow(purgeA);
        BeneficiariesSummaryResponse atBoundary = await db.Service.SummaryAsync(Filter(), default);
        Assert.Equal(1, atBoundary.ExpiringWithin7Days); // only C remains
        Assert.Equal(2, atBoundary.Archived);

        db.Clock.SetUtcNow(purgeA.AddDays(1));
        await db.ExecuteAsync(
            "update director.archives set status = 'OperationallyDeleted' where tenant_id = @tenantId",
            new NpgsqlParameter("tenantId", NpgsqlDbType.Uuid) { Value = TenantA });
        BeneficiariesSummaryResponse afterDelete = await db.Service.SummaryAsync(Filter(), default);
        Assert.Equal(3, afterDelete.Registered);
        Assert.Equal(2, afterDelete.Benefited);
        Assert.Equal(1, afterDelete.Archived);

        BeneficiaryDetailResponse? detail = await db.Service.GetAsync(TenantA, default);
        Assert.NotNull(detail);
        Assert.Equal("OperationallyDeleted", detail!.Beneficiary.ArchiveStatus);
        Assert.Equal(0, detail.Beneficiary.ArchiveDaysRemaining);
        Assert.True(detail.Beneficiary.Benefited);
        Assert.True(detail.Beneficiary.Trial);
    }

    [PostgreSql19Fact]
    public async Task V20DetailsTimelineHasNoDirectorOrOfficeIdentity()
    {
        await using BeneficiariesTestDb db = await BeneficiariesTestDb.CreateAsync(Now0);

        BeneficiaryDetailResponse? detail = await db.Service.GetAsync(TenantA, default);
        Assert.NotNull(detail);
        Assert.Contains(detail!.Timeline, e => e.Kind == "Trial" && e.Status == "TrialActive");
        Assert.Contains(detail.Timeline, e => e.Kind == "License" && e.Status == "Paid");
        Assert.Contains(detail.Timeline, e => e.Kind == "Archive" && e.Status == "Sealed" && e.Generation == 1);
        Assert.Contains(detail.Timeline, e => e.Kind == "Assignment" && e.Status == "Ended");
        BeneficiaryLinkedRequestResponse linked = Assert.Single(detail.LinkedRequests);
        Assert.Equal("Join", linked.Kind);

        string json = JsonSerializer.Serialize(detail, WebJsonOptions);
        Assert.DoesNotContain(DirectorA1.ToString(), json, StringComparison.Ordinal);
        Assert.DoesNotContain(DirectorA2.ToString(), json, StringComparison.Ordinal);
        Assert.DoesNotContain("SIM-PAY-A1", json, StringComparison.Ordinal);
        Assert.DoesNotContain("directorId", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("localUserId", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("paymentRef", json, StringComparison.OrdinalIgnoreCase);

        Assert.Null(await db.Service.GetAsync(Guid.NewGuid(), default));
    }

    [PostgreSql19Fact]
    public async Task V20EndpointsRequireVerifiedActorAndValidateFilters()
    {
        await using BeneficiariesTestDb db = await BeneficiariesTestDb.CreateAsync(Now0);
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton<BeneficiariesQueryService>(db.Service);
        await using WebApplication app = builder.Build();
        app.Use(async (context, next) =>
        {
            if (context.Request.Headers.TryGetValue("X-Owner", out Microsoft.Extensions.Primitives.StringValues raw)
                && Guid.TryParse(raw.FirstOrDefault(), out Guid actorId))
            {
                context.Items[typeof(DirectorActor)] = actorId;
            }

            await next();
        });
        new BeneficiariesDirectorModule().Map(app);
        await app.StartAsync();
        try
        {
            using HttpClient client = app.GetTestServer().CreateClient();
            using var owner = new HttpRequestMessage(HttpMethod.Get, "/api/v1/platform/beneficiaries/summary");
            owner.Headers.Add("X-Owner", Guid.NewGuid().ToString());
            using HttpResponseMessage unauthorized = await client.SendAsync(
                new HttpRequestMessage(HttpMethod.Get, "/api/v1/platform/beneficiaries/summary"));
            Assert.Equal(System.Net.HttpStatusCode.Unauthorized, unauthorized.StatusCode);

            using HttpResponseMessage summary = await client.SendAsync(owner);
            Assert.Equal(System.Net.HttpStatusCode.OK, summary.StatusCode);
            using JsonDocument summaryJson = JsonDocument.Parse(await summary.Content.ReadAsStringAsync());
            Assert.Equal(3, summaryJson.RootElement.GetProperty("registered").GetInt64());

            using HttpResponseMessage list = await client.SendAsync(GetWithOwner("/api/v1/platform/beneficiaries?q=SIM-A001"));
            Assert.Equal(System.Net.HttpStatusCode.OK, list.StatusCode);
            using JsonDocument listJson = JsonDocument.Parse(await list.Content.ReadAsStringAsync());
            Assert.Equal(1, listJson.RootElement.GetProperty("total").GetInt64());

            using HttpResponseMessage bad = await client.SendAsync(GetWithOwner("/api/v1/platform/beneficiaries?activity=bogus"));
            Assert.Equal(System.Net.HttpStatusCode.UnprocessableEntity, bad.StatusCode);

            using HttpResponseMessage missing = await client.SendAsync(
                GetWithOwner(FormattableString.Invariant($"/api/v1/platform/beneficiaries/{Guid.NewGuid()}")));
            Assert.Equal(System.Net.HttpStatusCode.NotFound, missing.StatusCode);
        }
        finally
        {
            await app.StopAsync();
        }
    }

    private static HttpRequestMessage GetWithOwner(string url)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Add("X-Owner", Guid.NewGuid().ToString());
        return request;
    }

    private sealed class BeneficiariesTestDb : IAsyncDisposable
    {
        private readonly string _admin;
        private readonly string _name;
        private readonly NpgsqlDataSource _source;

        private BeneficiariesTestDb(string admin, string name, string connectionString, StubClock clock)
        {
            _admin = admin;
            _name = name;
            Clock = clock;
            _source = NpgsqlDataSource.Create(connectionString);
            Service = new BeneficiariesQueryService(_source, clock);
            ConnectionString = connectionString;
        }

        internal StubClock Clock { get; }
        internal BeneficiariesQueryService Service { get; }
        internal string ConnectionString { get; }

        internal static async Task<BeneficiariesTestDb> CreateAsync(DateTimeOffset now)
        {
            string admin = Environment.GetEnvironmentVariable(Phase2PostgreSqlAcceptanceFixture.ConnectionStringVariable)
                ?? throw new InvalidOperationException("A disposable PostgreSQL 19 test server is required.");
            string name = "pencil2_phase2_" + Guid.NewGuid().ToString("N");
            string connectionString = await Phase2NpgsqlAdmin.CreateDisposableDatabaseAsync(admin, name);
            var db = new BeneficiariesTestDb(admin, name, connectionString, new StubClock(now));
            await using (NpgsqlConnection connection = await db._source.OpenConnectionAsync())
            {
                await using NpgsqlCommand schema = connection.CreateCommand();
                schema.CommandText = SchemaSql;
                await schema.ExecuteNonQueryAsync();

                await using NpgsqlCommand seed = connection.CreateCommand();
                seed.CommandText = SeedSql;
                seed.Parameters.AddWithValue("now", now);
                await seed.ExecuteNonQueryAsync();
            }

            return db;
        }

        internal async Task ExecuteAsync(string sql, params NpgsqlParameter[] parameters)
        {
            await using NpgsqlConnection connection = await _source.OpenConnectionAsync();
            await using NpgsqlCommand command = connection.CreateCommand();
            command.CommandText = sql;
            command.Parameters.AddRange(parameters);
            await command.ExecuteNonQueryAsync();
        }

        public async ValueTask DisposeAsync()
        {
            await _source.DisposeAsync();
            await Phase2NpgsqlAdmin.DropDisposableDatabaseAsync(_admin, _name);
        }

        private const string SchemaSql = """
            create schema director;
            create table director.school_profiles (
                tenant_id uuid primary key, school_code text unique, school_name text,
                academy text, directorate text, commune text, cycles text[],
                created_at timestamptz not null default now());
            create table director.school_requests (
                id uuid primary key, director_id uuid, tenant_id uuid null, kind text,
                school_code text, school_name text, academy text, directorate text,
                commune text, cycles text[], status text, revision bigint default 1,
                message text null, created_at timestamptz default now());
            create table director.assignments (
                id uuid primary key, director_id uuid, tenant_id uuid,
                local_user_id bigint null, status text, version bigint default 1,
                starts_at timestamptz null, ends_at timestamptz null);
            create table director.licenses (
                director_id uuid primary key, kind text, starts_at timestamptz,
                ends_at timestamptz, revision bigint default 1, operation_id uuid unique);
            create table director.license_ledger (
                operation_id uuid primary key, director_id uuid, request_id uuid null,
                kind text, starts_at timestamptz, ends_at timestamptz,
                payment_ref text unique null, created_at timestamptz default now());
            create table director.trials (
                director_id uuid primary key, tenant_id uuid, workspace_id uuid unique,
                status text, starts_at timestamptz null, ends_at timestamptz null,
                revision bigint default 1);
            create table director.archives (
                id uuid primary key, tenant_id uuid, generation bigint, cutoff timestamptz,
                purge_at timestamptz, status text, revision bigint default 1,
                claim_id uuid null, manifest_ref text null, unique (tenant_id, generation));
            """;

        private const string SeedSql = """
            insert into director.school_profiles values
              ('aaaaaaaa-0000-0000-0000-00000000000a', 'SIM-A001', 'مؤسسة الأمل الاصطناعية',
               'جهة الدار البيضاء - سطات', 'مديرية عين السبع', 'عين السبع',
               array['ابتدائي','إعدادي'], @now - interval '400 days'),
              ('bbbbbbbb-0000-0000-0000-00000000000b', 'SIM-B002', 'مؤسسة النور الاصطناعية',
               'جهة الرباط - سلا - القنيطرة', 'مديرية الرباط', 'الرباط',
               array['تأهيلي'], @now - interval '30 days'),
              ('cccccccc-0000-0000-0000-00000000000c', 'SIM-C003', 'مؤسسة الصفاء الاصطناعية',
               null, null, null, array[]::text[], @now - interval '20 days');
            insert into director.assignments values
              (gen_random_uuid(), 'a1111111-0000-0000-0000-0000000000a1',
               'aaaaaaaa-0000-0000-0000-00000000000a', 7, 'Ended', 3,
               @now - interval '400 days', @now - interval '10 days'),
              (gen_random_uuid(), 'a2222222-0000-0000-0000-0000000000a2',
               'aaaaaaaa-0000-0000-0000-00000000000a', 9, 'Verified', 1,
               @now - interval '2 days', null),
              (gen_random_uuid(), 'b1111111-0000-0000-0000-0000000000b1',
               'bbbbbbbb-0000-0000-0000-00000000000b', 3, 'Active', 1,
               @now - interval '30 days', null);
            insert into director.licenses values
              ('a1111111-0000-0000-0000-0000000000a1', 'Paid',
               @now - interval '2400 hours', @now + interval '265 days', 1, gen_random_uuid()),
              ('b1111111-0000-0000-0000-0000000000b1', 'Grant',
               @now - interval '30 days', @now + interval '300 days', 1, gen_random_uuid());
            insert into director.license_ledger values
              (gen_random_uuid(), 'a1111111-0000-0000-0000-0000000000a1', null, 'Paid',
               @now - interval '2400 hours', @now + interval '265 days', 'SIM-PAY-A1', @now - interval '2400 hours'),
              (gen_random_uuid(), 'b1111111-0000-0000-0000-0000000000b1', null, 'Grant',
               @now - interval '30 days', @now + interval '300 days', null, @now - interval '30 days');
            insert into director.trials values
              ('a2222222-0000-0000-0000-0000000000a2',
               'aaaaaaaa-0000-0000-0000-00000000000a', gen_random_uuid(), 'TrialActive',
               @now - interval '2 days', @now + interval '28 days', 1);
            insert into director.archives values
              (gen_random_uuid(), 'aaaaaaaa-0000-0000-0000-00000000000a', 1,
               @now - interval '10 days', @now + interval '7 days', 'Sealed', 1, null, 'sim-manifest-a'),
              (gen_random_uuid(), 'cccccccc-0000-0000-0000-00000000000c', 1,
               @now - interval '20 days', @now + interval '7 days' + interval '1 second',
               'PurgePending', 1, null, null);
            insert into director.school_requests values
              (gen_random_uuid(), 'b1111111-0000-0000-0000-0000000000b1', null, 'New',
               'SIM-D004', 'مؤسسة رابعة معلقة', null, null, null, array['ابتدائي'],
               'Pending', 1, null, @now - interval '1 day'),
              ('d4444444-0000-0000-0000-0000000000d4', 'a2222222-0000-0000-0000-0000000000a2',
               'aaaaaaaa-0000-0000-0000-00000000000a', 'Join', 'SIM-A001',
               'مؤسسة الأمل الاصطناعية', 'جهة الدار البيضاء - سطات', 'مديرية عين السبع',
               'عين السبع', array['ابتدائي','إعدادي'], 'Approved', 2, null, @now - interval '5 days');
            """;
    }

    private sealed class StubClock(DateTimeOffset initial) : TimeProvider
    {
        private DateTimeOffset _now = initial;

        internal void SetUtcNow(DateTimeOffset value) => _now = value;

        public override DateTimeOffset GetUtcNow() => _now;

        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;

        public override long GetTimestamp() => _now.Ticks;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    }
}
