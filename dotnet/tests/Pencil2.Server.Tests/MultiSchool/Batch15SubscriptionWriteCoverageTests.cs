using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using NpgsqlTypes;
using Pencil2.Server.Tenancy;
using Pencil2.Server.Tenancy.Subscriptions;
using Xunit;

namespace Pencil2.Server.Tests.MultiSchool;

/// <summary>
/// Wave-9 task 3 coverage for the central subscription write policy
/// (feature 15, disabled by default): the runtime rule set is proven against
/// a live scan of Endpoints/*.cs and against the wave-8 inventory, and the
/// middleware is proven fail-closed gate-on, pass-through gate-off, with
/// zero guard/store calls on every ungated or excluded path. Live cases run
/// on the disposable loopback PostgreSQL 19 fixture with synthetic data
/// only. No contractual period/grace value is asserted as decided.
/// Stage-08 repair: the scan also covers Tenancy/OfficeBindingEndpoints.cs
/// (creating/redeeming/revoking office bindings and issuing enrollment
/// tokens are write-gated BusinessWrites, V12/V25), and the middleware
/// cases prove those routes call the guard and fail closed when denied.
/// </summary>
public sealed class Batch15SubscriptionWriteCoverageTests(DisposableCluster cluster) : IClassFixture<DisposableCluster>
{
    private static readonly Guid TenantId = Guid.Parse("55555555-5555-5555-5555-555555555555");

    // ----------------------------------------------------- source-scan coverage

    private sealed record ScannedRoute(string Method, string FullTemplate, string HandlerName, string EndpointFile);

    private static DirectoryInfo LocateEndpointsDirectory([CallerFilePath] string callerFilePath = "")
    {
        string[] roots =
        [
            Path.GetDirectoryName(callerFilePath) ?? string.Empty,
            AppContext.BaseDirectory,
            Directory.GetCurrentDirectory(),
        ];
        foreach (string root in roots)
        {
            DirectoryInfo? directory = string.IsNullOrEmpty(root) ? null : new DirectoryInfo(root);
            for (int depth = 0; depth < 16 && directory is not null; depth++)
            {
                string candidate = Path.Combine(
                    directory.FullName, "dotnet", "src", "Pencil2.Server", "Endpoints");
                if (Directory.Exists(candidate))
                {
                    return new DirectoryInfo(candidate);
                }

                directory = directory.Parent;
            }
        }

        throw new DirectoryNotFoundException("Could not locate dotnet/src/Pencil2.Server/Endpoints from the test tree.");
    }

    private static List<ScannedRoute> ScanEndpointWriteRoutes([CallerFilePath] string callerFilePath = "")
    {
        DirectoryInfo endpoints = LocateEndpointsDirectory(callerFilePath);
        var groupPattern = new Regex(
            @"RouteGroupBuilder\s+(\w+)\s*=\s*\w+\.MapGroup\(""([^""]*)""\)", RegexOptions.CultureInvariant);
        // Stage-08: OfficeBindingEndpoints maps its auth group via the
        // OfficeBindingRequestGuard.BaseAuthPath constant, not a literal.
        var groupConstPattern = new Regex(
            @"RouteGroupBuilder\s+(\w+)\s*=\s*\w+\.MapGroup\(([\w.]+)\)", RegexOptions.CultureInvariant);
        var loopPattern = new Regex(
            @"foreach\s*\(\s*string\s+(\w+)\s+in\s+new\[\]\s*\{([^}]*)\}\)", RegexOptions.CultureInvariant);
        var routePattern = new Regex(
            @"(\w+)\.Map(Post|Put|Delete|Patch)\(\s*(?:""([^""]*)""|(\w+))\s*,\s*([A-Za-z0-9_.]+)",
            RegexOptions.CultureInvariant);
        var quotedPattern = new Regex("\"([^\"]*)\"", RegexOptions.CultureInvariant);

        // String constants of OfficeBindingRequestGuard (BaseAuthPath etc.),
        // resolved so the scan sees the same prefixes routing uses.
        var guardConstants = new Dictionary<string, string>(StringComparer.Ordinal);
        string guardPath = Path.Combine(endpoints.FullName, "..", "Tenancy", "OfficeBindingRequestGuard.cs");
        if (File.Exists(guardPath))
        {
            var constPattern = new Regex(
                @"const string (\w+) = ""([^""]*)"";", RegexOptions.CultureInvariant);
            foreach (Match match in constPattern.Matches(File.ReadAllText(guardPath)))
            {
                guardConstants[match.Groups[1].Value] = match.Groups[2].Value;
            }
        }

        var scanned = new List<ScannedRoute>();
        IEnumerable<FileInfo> files = endpoints.GetFiles("*.cs")
            .OrderBy(f => f.Name, StringComparer.Ordinal)
            .Concat(
            [
                new FileInfo(Path.Combine(endpoints.FullName, "..", "Tenancy", "OfficeBindingEndpoints.cs")),
                new FileInfo(Path.Combine(endpoints.FullName, "..", "Tenancy", "OfficeSuspensionEndpoints.cs")),
            ]);
        foreach (FileInfo file in files)
        {
            string text = File.ReadAllText(file.FullName);
            var groups = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (Match match in groupPattern.Matches(text))
            {
                groups[match.Groups[1].Value] = match.Groups[2].Value;
            }

            foreach (Match match in groupConstPattern.Matches(text))
            {
                string reference = match.Groups[2].Value;
                string constName = reference[(reference.LastIndexOf('.') + 1)..];
                if (guardConstants.TryGetValue(constName, out string? prefix))
                {
                    groups[match.Groups[1].Value] = prefix;
                }
            }

            var loopRoutes = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (Match match in loopPattern.Matches(text))
            {
                loopRoutes[match.Groups[1].Value] = quotedPattern.Matches(match.Groups[2].Value)
                    .Select(m => m.Groups[1].Value)
                    .ToList();
            }

            foreach (Match match in routePattern.Matches(text))
            {
                string receiver = match.Groups[1].Value;
                string method = match.Groups[2].Value.ToUpperInvariant();
                string handler = match.Groups[5].Value;
                handler = handler[(handler.LastIndexOf('.') + 1)..];
                string prefix = receiver == "app" ? string.Empty : groups[receiver];
                if (match.Groups[3].Success)
                {
                    scanned.Add(new ScannedRoute(method, prefix + match.Groups[3].Value, handler, file.Name));
                }
                else
                {
                    // Loop-mapped route (DailyAbsencesEndpoints daily-save pair).
                    foreach (string template in loopRoutes[match.Groups[4].Value])
                    {
                        scanned.Add(new ScannedRoute(method, prefix + template, handler, file.Name));
                    }
                }
            }
        }

        return scanned;
    }

    [Fact]
    public void SourceScanOfEndpointsMatchesPolicyRulesExactly()
    {
        List<ScannedRoute> scanned = ScanEndpointWriteRoutes();
        List<SubscriptionWriteRouteRule> rules = SubscriptionWritePolicy.Rules.ToList();

        // 125 syntactic Endpoints mappings (the daily-save loop maps two
        // runtime templates -> 126) plus the 4 stage-08 Tenancy
        // office-binding mappings and one successor approval -> 131 of each.
        Assert.Equal(131, scanned.Count);
        Assert.Equal(131, rules.Count);

        var scannedSet = scanned.Select(r => (r.Method, r.FullTemplate, r.HandlerName, r.EndpointFile)).ToHashSet();
        var ruleSet = rules.Select(r => (r.Method, r.FullTemplate, r.HandlerName, r.EndpointFile)).ToHashSet();
        string onlyScanned = string.Join("; ", scannedSet.Except(ruleSet).OrderBy(x => x.FullTemplate));
        string onlyRules = string.Join("; ", ruleSet.Except(scannedSet).OrderBy(x => x.FullTemplate));
        Assert.True(scannedSet.SetEquals(ruleSet),
            $"Unclassified or stale write routes. Only in Endpoints scan: [{onlyScanned}]. Only in policy: [{onlyRules}].");
    }

    [Fact]
    public void PolicyRulesExpandTheWave8InventoryExactlyOnce()
    {
        // Stage-08: +4 office-binding BusinessWrites from
        // Tenancy/OfficeBindingEndpoints.cs (124 -> 128 entries,
        // 100 -> 104 gated inventory entries; 125 -> 129 rules, 101 -> 105 gated).
        IReadOnlyList<SubscriptionWritePathEntry> entries = SubscriptionWritePathInventory.Entries;
        Assert.Equal(130, entries.Count);
        Assert.Equal(106, SubscriptionWritePathInventory.WriteGatedEntries.Count());

        IReadOnlyList<SubscriptionWriteRouteRule> rules = SubscriptionWritePolicy.Rules;
        Assert.Equal(104, rules.Count(r => r.Kind == SubscriptionWritePathKind.BusinessWrite));
        Assert.Equal(2, rules.Count(r => r.Kind == SubscriptionWritePathKind.ImportPreview));
        Assert.Equal(1, rules.Count(r => r.Kind == SubscriptionWritePathKind.SideEffectRead));
        Assert.Equal(19, rules.Count(r => r.Kind == SubscriptionWritePathKind.ReadQuery));
        Assert.Equal(3, rules.Count(r => r.Kind == SubscriptionWritePathKind.Authentication));
        Assert.Equal(2, rules.Count(r => r.Kind == SubscriptionWritePathKind.AuditContinuation));
        Assert.Equal(107, rules.Count(r => r.IsWriteGated));
        Assert.Equal(24, rules.Count(r => !r.IsWriteGated));

        foreach (SubscriptionWritePathEntry entry in entries)
        {
            int matches = rules.Count(r =>
                r.HandlerName == entry.HandlerName && r.EndpointFile == entry.EndpointFile && r.Kind == entry.Kind);
            int expected = entry.HandlerName == "SaveDailyAbsencesAsync" ? 2 : 1;
            Assert.True(matches == expected,
                $"Inventory entry {entry.EndpointFile} {entry.HandlerName} ({entry.Kind}) matched {matches} rules, expected {expected}.");
        }
    }

    [Fact]
    public void EveryRuleClassifiesToItsOwnKind()
    {
        foreach (SubscriptionWriteRouteRule rule in SubscriptionWritePolicy.Rules)
        {
            string concretePath = "/" + string.Join("/", rule.FullTemplate
                .Split('/', StringSplitOptions.RemoveEmptyEntries)
                .Select(segment => segment.StartsWith('{')
                    ? segment.EndsWith(":guid}", StringComparison.Ordinal)
                        ? "22222222-2222-2222-2222-222222222222"
                        : "42"
                    : segment));
            SubscriptionWriteClassification result = SubscriptionWritePolicy.Classify(rule.Method, concretePath);
            Assert.Equal(
                rule.IsWriteGated
                    ? SubscriptionWriteClassificationOutcome.WriteGated
                    : SubscriptionWriteClassificationOutcome.WriteUngated,
                result.Outcome);
            Assert.Equal(rule, result.Rule);
        }
    }

    [Theory]
    // Explicit exclusions: operator, activation, monitoring, transport, draft key.
    [InlineData("POST", "/api/v1/platform/123e4567-e89b-12d3-a456-426614174000/renew", SubscriptionWriteClassificationOutcome.ExplicitlyExcluded)]
    [InlineData("POST", "/api/v1/auth/invitations/preview", SubscriptionWriteClassificationOutcome.ExplicitlyExcluded)]
    [InlineData("POST", "/api/v1/drafts/access", SubscriptionWriteClassificationOutcome.ExplicitlyExcluded)]
    [InlineData("POST", "/api/v1/office-telemetry", SubscriptionWriteClassificationOutcome.ExplicitlyExcluded)]
    [InlineData("POST", "/api/v1/office-realtime/negotiate", SubscriptionWriteClassificationOutcome.ExplicitlyExcluded)]
    [InlineData("POST", "/monitor/login", SubscriptionWriteClassificationOutcome.ExplicitlyExcluded)]
    // Stage-08 office bindings: creating/redeeming a binding, issuing an
    // enrollment token and revoking a binding are write-gated (V12/V25).
    [InlineData("POST", "/api/v1/auth/office-bindings/bind-directeur", SubscriptionWriteClassificationOutcome.WriteGated)]
    [InlineData("POST", "/api/v1/auth/office-bindings/redeem", SubscriptionWriteClassificationOutcome.WriteGated)]
    [InlineData("POST", "/api/v1/admin/office-bindings/enrollments", SubscriptionWriteClassificationOutcome.WriteGated)]
    [InlineData("POST", "/api/v1/admin/office-bindings/22222222-2222-2222-2222-222222222222/revoke", SubscriptionWriteClassificationOutcome.WriteGated)]
    [InlineData("POST", "/api/v1/admin/offices/22222222-2222-2222-2222-222222222222/reapprove", SubscriptionWriteClassificationOutcome.WriteGated)]
    // Compensation: GET is read-only even with ?seed=true, explicit POST seed is write-gated.
    [InlineData("GET", "/api/v1/staff/compensation", SubscriptionWriteClassificationOutcome.ReadMethod)]
    [InlineData("POST", "/api/v1/staff/compensation/seed", SubscriptionWriteClassificationOutcome.WriteGated)]
    // Read methods are never gated, even on a gated template.
    [InlineData("GET", "/api/v1/auth/office-bindings/current", SubscriptionWriteClassificationOutcome.ReadMethod)]
    [InlineData("GET", "/api/v1/admin/office-bindings", SubscriptionWriteClassificationOutcome.ReadMethod)]
    [InlineData("GET", "/api/v1/grades/store/save", SubscriptionWriteClassificationOutcome.ReadMethod)]
    [InlineData("GET", "/api/v1/imports/commit", SubscriptionWriteClassificationOutcome.ReadMethod)]
    // Unclassified school writes fail closed; writes outside /api/v1/ are not ours.
    [InlineData("POST", "/api/v1/brand-new-write", SubscriptionWriteClassificationOutcome.UnknownSchoolWrite)]
    [InlineData("POST", "/other/write", SubscriptionWriteClassificationOutcome.NonSchoolRequest)]
    public void ClassificationEdgeCases(string method, string path, SubscriptionWriteClassificationOutcome expected)
    {
        Assert.Equal(expected, SubscriptionWritePolicy.Classify(method, path).Outcome);
    }

    // ------------------------------------------------------------ pure middleware

    private static (DefaultHttpContext Context, MemoryStream Body) MakeContext(
        string method, string path, Guid? tenantId = null, string? tenantKind = null)
    {
        var context = new DefaultHttpContext
        {
            RequestAborted = CancellationToken.None,
        };
        context.Request.Method = method;
        context.Request.Path = path;
        var body = new MemoryStream();
        context.Response.Body = body;
        if (tenantId is { } id)
        {
            context.SetTenantBinding(new TenantRequestBinding(id, "DEMO-A", 1, tenantKind));
        }

        return (context, body);
    }

    private static SubscriptionEnforcementDecision Decision(bool graceWarning = false) => new(
        TenantOperationalState.Active, SubscriptionState.Active, Allowed: true, IsWrite: true,
        GateEnabled: true, IsGraceWarningRequired: graceWarning, "TestAllow", "synthetic");

    private sealed class GuardProbe
    {
        public int Calls;
        public Guid? TenantId;
        public TenantOperationalState? Operational;
        public Func<Task<SubscriptionEnforcementDecision>> Behavior =
            () => Task.FromResult(Decision());

        public Task<SubscriptionEnforcementDecision> Invoke(Guid tenantId, TenantOperationalState operational, CancellationToken ct)
        {
            Calls++;
            TenantId = tenantId;
            Operational = operational;
            return Behavior();
        }
    }

    private static SubscriptionWritePolicyMiddleware Middleware(
        GuardProbe probe, bool enabled, out Func<int> nextCalls)
    {
        int calls = 0;
        nextCalls = () => calls;
        return new SubscriptionWritePolicyMiddleware(
            _ => { calls++; return Task.CompletedTask; },
            probe.Invoke,
            new SubscriptionWritePolicyOptions(enabled));
    }

    [Fact]
    public void PolicyOptionsDefaultToDisabled()
    {
        Assert.False(new SubscriptionWritePolicyOptions().Enabled);

        var services = new ServiceCollection();
        services.AddSubscriptionWritePolicy(new ConfigurationBuilder().Build());
        using ServiceProvider provider = services.BuildServiceProvider();
        Assert.False(provider.GetRequiredService<SubscriptionWritePolicyOptions>().Enabled);
    }

    [Fact]
    public async Task MiddlewareGateOffPassesGatedWriteWithoutGuardOrBinding()
    {
        var probe = new GuardProbe
        {
            Behavior = () => throw new InvalidOperationException("guard must not run while disabled"),
        };
        SubscriptionWritePolicyMiddleware middleware = Middleware(probe, enabled: false, out Func<int> nextCalls);
        (DefaultHttpContext context, _) = MakeContext("POST", "/api/v1/grades/store/save-many");

        await middleware.InvokeAsync(context);

        Assert.Equal(1, nextCalls());
        Assert.Equal(0, probe.Calls);
        Assert.Equal(200, context.Response.StatusCode);
    }

    [Fact]
    public async Task MiddlewareGateOnCallsGuardOnceWithResolvedTenant()
    {
        var probe = new GuardProbe();
        SubscriptionWritePolicyMiddleware middleware = Middleware(probe, enabled: true, out Func<int> nextCalls);
        (DefaultHttpContext context, _) = MakeContext(
            "POST", "/api/v1/grades/store/save-many", TenantId, tenantKind: "Trial");

        await middleware.InvokeAsync(context);

        Assert.Equal(1, nextCalls());
        Assert.Equal(1, probe.Calls);
        Assert.Equal(TenantId, probe.TenantId);
        Assert.Equal(TenantOperationalState.Active, probe.Operational);
    }

    [Fact]
    public async Task MiddlewareGateOnDenialReturns403ReasonCodeOnly()
    {
        var probe = new GuardProbe
        {
            Behavior = () => throw new SubscriptionWriteDeniedException("SubscriptionExpired"),
        };
        SubscriptionWritePolicyMiddleware middleware = Middleware(probe, enabled: true, out Func<int> nextCalls);
        (DefaultHttpContext context, MemoryStream body) = MakeContext(
            "POST", "/api/v1/imports/commit", TenantId);

        await middleware.InvokeAsync(context);

        Assert.Equal(0, nextCalls());
        Assert.Equal(StatusCodes.Status403Forbidden, context.Response.StatusCode);
        string payload = Encoding.UTF8.GetString(body.ToArray());
        Assert.Contains("SubscriptionExpired", payload);
        Assert.DoesNotContain(TenantId.ToString(), payload);
    }

    [Fact]
    public async Task MiddlewareGateOnGatedWriteWithoutBindingFailsClosed()
    {
        var probe = new GuardProbe();
        SubscriptionWritePolicyMiddleware middleware = Middleware(probe, enabled: true, out Func<int> nextCalls);
        (DefaultHttpContext context, MemoryStream body) = MakeContext("DELETE", "/api/v1/grades/store/7");

        await middleware.InvokeAsync(context);

        Assert.Equal(0, nextCalls());
        Assert.Equal(0, probe.Calls);
        Assert.Equal(StatusCodes.Status403Forbidden, context.Response.StatusCode);
        Assert.Contains(SubscriptionWritePolicy.TenantBindingMissingCode, Encoding.UTF8.GetString(body.ToArray()));
    }

    [Theory]
    [InlineData("POST", "/api/v1/grades/store/list")]
    [InlineData("POST", "/api/v1/auth/login")]
    [InlineData("POST", "/api/v1/students/access-codes/output-audit")]
    [InlineData("POST", "/api/v1/platform/123e4567-e89b-12d3-a456-426614174000/renew")]
    [InlineData("POST", "/api/v1/auth/invitations/activate")]
    [InlineData("POST", "/api/v1/drafts/access")]
    [InlineData("POST", "/api/v1/office-telemetry")]
    [InlineData("POST", "/monitor/login")]
    [InlineData("GET", "/api/v1/grades/store/save")]
    public async Task MiddlewareGateOnUngatedAndExcludedPathsNeverCallGuard(string method, string path)
    {
        var probe = new GuardProbe
        {
            Behavior = () => throw new SubscriptionWriteDeniedException("must not be consulted"),
        };
        SubscriptionWritePolicyMiddleware middleware = Middleware(probe, enabled: true, out Func<int> nextCalls);
        (DefaultHttpContext context, _) = MakeContext(method, path, TenantId);

        await middleware.InvokeAsync(context);

        Assert.Equal(1, nextCalls());
        Assert.Equal(0, probe.Calls);
    }

    [Fact]
    public async Task MiddlewareGateOnUnknownSchoolWriteFailsClosed()
    {
        var probe = new GuardProbe();
        SubscriptionWritePolicyMiddleware middleware = Middleware(probe, enabled: true, out Func<int> nextCalls);
        (DefaultHttpContext context, MemoryStream body) = MakeContext(
            "POST", "/api/v1/brand-new-write", TenantId);

        await middleware.InvokeAsync(context);

        Assert.Equal(0, nextCalls());
        Assert.Equal(0, probe.Calls);
        Assert.Equal(StatusCodes.Status403Forbidden, context.Response.StatusCode);
        Assert.Contains(SubscriptionWritePolicy.UnknownWritePathCode, Encoding.UTF8.GetString(body.ToArray()));
    }

    [Fact]
    public async Task MiddlewareTrialTenantKindDoesNotOpenSubscription()
    {
        // "Trial" is a tenant kind here, not a subscription state: the guard
        // decision governs identically for a Trial-bound request.
        var denying = new GuardProbe
        {
            Behavior = () => throw new SubscriptionWriteDeniedException("SubscriptionReadOnly"),
        };
        SubscriptionWritePolicyMiddleware deniedMiddleware = Middleware(denying, enabled: true, out Func<int> deniedNext);
        (DefaultHttpContext deniedContext, _) = MakeContext(
            "POST", "/api/v1/absences/daily-save-checked", TenantId, tenantKind: "Trial");
        await deniedMiddleware.InvokeAsync(deniedContext);
        Assert.Equal(0, deniedNext());
        Assert.Equal(StatusCodes.Status403Forbidden, deniedContext.Response.StatusCode);

        var allowing = new GuardProbe();
        SubscriptionWritePolicyMiddleware allowedMiddleware = Middleware(allowing, enabled: true, out Func<int> allowedNext);
        (DefaultHttpContext allowedContext, _) = MakeContext(
            "POST", "/api/v1/absences/daily-save-checked", TenantId, tenantKind: "Trial");
        await allowedMiddleware.InvokeAsync(allowedContext);
        Assert.Equal(1, allowedNext());
    }

    [Theory]
    [InlineData("POST", "/api/v1/auth/office-bindings/bind-directeur")]
    [InlineData("POST", "/api/v1/auth/office-bindings/redeem")]
    [InlineData("POST", "/api/v1/admin/office-bindings/enrollments")]
    [InlineData("POST", "/api/v1/admin/office-bindings/22222222-2222-2222-2222-222222222222/revoke")]
    [InlineData("POST", "/api/v1/admin/offices/22222222-2222-2222-2222-222222222222/reapprove")]
    public async Task MiddlewareGateOnOfficeBindingWritesCallGuardOnce(string method, string path)
    {
        // Stage-08 (V25): office binding creation/revocation rows are
        // write-gated like every other business write while the
        // entitlement is valid.
        var probe = new GuardProbe();
        SubscriptionWritePolicyMiddleware middleware = Middleware(probe, enabled: true, out Func<int> nextCalls);
        (DefaultHttpContext context, _) = MakeContext(method, path, TenantId);

        await middleware.InvokeAsync(context);

        Assert.Equal(1, nextCalls());
        Assert.Equal(1, probe.Calls);
        Assert.Equal(TenantId, probe.TenantId);
    }

    [Fact]
    public async Task MiddlewareGateOnOfficeBindingCreationDeniedWhileReadOnly()
    {
        // V12: with an expired (read-only) entitlement, creating an office
        // binding is denied; only the stable reason code reaches the body.
        var probe = new GuardProbe
        {
            Behavior = () => throw new SubscriptionWriteDeniedException("DirectorLicenseExpired"),
        };
        SubscriptionWritePolicyMiddleware middleware = Middleware(probe, enabled: true, out Func<int> nextCalls);
        (DefaultHttpContext context, MemoryStream body) = MakeContext(
            "POST", "/api/v1/auth/office-bindings/bind-directeur", TenantId);

        await middleware.InvokeAsync(context);

        Assert.Equal(0, nextCalls());
        Assert.Equal(StatusCodes.Status403Forbidden, context.Response.StatusCode);
        string payload = Encoding.UTF8.GetString(body.ToArray());
        Assert.Contains("DirectorLicenseExpired", payload);
        Assert.DoesNotContain(TenantId.ToString(), payload);
    }

    [Fact]
    public async Task MiddlewareCompensationGetPassesAndSeedPostDeniedWhileReadOnly()
    {
        var probe = new GuardProbe
        {
            Behavior = () => throw new SubscriptionWriteDeniedException("SubscriptionReadOnly"),
        };
        SubscriptionWritePolicyMiddleware middleware = Middleware(probe, enabled: true, out Func<int> nextCalls);

        (DefaultHttpContext getContext, _) = MakeContext("GET", "/api/v1/staff/compensation", TenantId);
        getContext.Request.QueryString = new QueryString("?seed=true");
        await middleware.InvokeAsync(getContext);

        Assert.Equal(1, nextCalls());
        Assert.Equal(0, probe.Calls);

        (DefaultHttpContext postContext, MemoryStream postBody) = MakeContext("POST", "/api/v1/staff/compensation/seed", TenantId);
        await middleware.InvokeAsync(postContext);

        Assert.Equal(1, nextCalls());
        Assert.Equal(1, probe.Calls);
        Assert.Equal(StatusCodes.Status403Forbidden, postContext.Response.StatusCode);
        Assert.Contains("SubscriptionReadOnly", Encoding.UTF8.GetString(postBody.ToArray()));
    }

    [Fact]
    public async Task MiddlewareGracePassThroughFlagsWarningItem()
    {
        var probe = new GuardProbe { Behavior = () => Task.FromResult(Decision(graceWarning: true)) };
        SubscriptionWritePolicyMiddleware middleware = Middleware(probe, enabled: true, out Func<int> nextCalls);
        (DefaultHttpContext context, _) = MakeContext("POST", "/api/v1/absences/daily-save", TenantId);

        await middleware.InvokeAsync(context);

        Assert.Equal(1, nextCalls());
        Assert.True(context.Items.TryGetValue(SubscriptionWritePolicy.GraceWarningItemKey, out object? flag));
        Assert.Equal(true, flag);
    }

    [Fact]
    public async Task MiddlewareGateOffRealGateNeverQueriesOfflineStore()
    {
        // Offline datasource (nothing listens on port 1): with the gate off
        // neither the short-circuit nor the gate may open a connection.
        await using NpgsqlDataSource offline = new NpgsqlDataSourceBuilder(
            "Host=127.0.0.1;Port=1;Database=postgres;Username=postgres").Build();
        var gate = new SubscriptionWriteGate(new RegistrySubscriptionStore(offline), TimeProvider.System, gateEnabled: false);
        int calls = 0;
        var middleware = new SubscriptionWritePolicyMiddleware(
            _ => { calls++; return Task.CompletedTask; },
            gate,
            new SubscriptionWritePolicyOptions(enabled: false));
        (DefaultHttpContext context, _) = MakeContext("POST", "/api/v1/imports/commit", TenantId);

        await middleware.InvokeAsync(context);

        Assert.Equal(1, calls);
    }

    // ---------------------------------------------------------------- live SCRAM

    [MultiSchoolPostgreSqlFact]
    public async Task MiddlewareEnforcesRealGateOverScramForTrialTenant()
    {
        MultiSchoolFixture db = await cluster.GetAsync();
        await ApplyMigrationAsync(db);
        Guid tenantId = await InsertTenantAsync(db.RegistryAdmin, "W9POL");
        await using NpgsqlDataSource source = new NpgsqlDataSourceBuilder(db.RegistryAdmin).Build();
        RegistrySubscriptionStore store = new(source);
        var admin = new PlatformAdminService(store);
        var gate = new SubscriptionWriteGate(store, TimeProvider.System, gateEnabled: true);
        ActorIdentityIsolated operatorActor = ActorIdentityIsolated.FromPlatformOperator(Guid.NewGuid());

        int nextCalls = 0;
        var middleware = new SubscriptionWritePolicyMiddleware(
            _ => { nextCalls++; return Task.CompletedTask; },
            gate,
            new SubscriptionWritePolicyOptions(enabled: true));

        async Task<DefaultHttpContext> InvokeWriteAsync()
        {
            (DefaultHttpContext context, _) = MakeContext(
                "POST", "/api/v1/grades/store/save-many", tenantId, tenantKind: "Trial");
            await middleware.InvokeAsync(context);
            return context;
        }

        // Missing subscription: fail closed, handler never runs.
        DefaultHttpContext missing = await InvokeWriteAsync();
        Assert.Equal(StatusCodes.Status403Forbidden, missing.Response.StatusCode);
        Assert.Equal(0, nextCalls);

        // Active contract: write proceeds.
        DateTimeOffset start = DateTimeOffset.UtcNow.AddDays(-30);
        DateTimeOffset end = DateTimeOffset.UtcNow.AddDays(30);
        await admin.RenewAsync(operatorActor, tenantId, Guid.NewGuid(), start, end, end.AddDays(7), end.AddDays(90),
            "synthetic wave9 coverage contract");
        DefaultHttpContext active = await InvokeWriteAsync();
        Assert.Equal(200, active.Response.StatusCode);
        Assert.Equal(1, nextCalls);

        // Commercial suspension: writes denied again (read-only outcome).
        await admin.SuspendSubscriptionAsync(operatorActor, tenantId, Guid.NewGuid(), "synthetic wave9 suspension");
        DefaultHttpContext suspended = await InvokeWriteAsync();
        Assert.Equal(StatusCodes.Status403Forbidden, suspended.Response.StatusCode);
        Assert.Equal(1, nextCalls);
    }

    [MultiSchoolPostgreSqlFact]
    public async Task MiddlewareDefaultOffPassesWithSuspendedSubscriptionOverScram()
    {
        MultiSchoolFixture db = await cluster.GetAsync();
        await ApplyMigrationAsync(db);
        Guid tenantId = await InsertTenantAsync(db.RegistryAdmin, "W9OFF");
        await using NpgsqlDataSource source = new NpgsqlDataSourceBuilder(db.RegistryAdmin).Build();
        RegistrySubscriptionStore store = new(source);
        var admin = new PlatformAdminService(store);
        ActorIdentityIsolated operatorActor = ActorIdentityIsolated.FromPlatformOperator(Guid.NewGuid());
        DateTimeOffset start = DateTimeOffset.UtcNow.AddDays(-30);
        DateTimeOffset end = DateTimeOffset.UtcNow.AddDays(30);
        await admin.RenewAsync(operatorActor, tenantId, Guid.NewGuid(), start, end, end.AddDays(7), end.AddDays(90),
            "synthetic wave9 default-off contract");
        await admin.SuspendSubscriptionAsync(operatorActor, tenantId, Guid.NewGuid(), "synthetic wave9 suspension");

        // Gate off (default): today's access, suspension row ignored entirely.
        var gate = new SubscriptionWriteGate(store, TimeProvider.System, gateEnabled: false);
        int nextCalls = 0;
        var middleware = new SubscriptionWritePolicyMiddleware(
            _ => { nextCalls++; return Task.CompletedTask; },
            gate,
            new SubscriptionWritePolicyOptions(enabled: false));
        (DefaultHttpContext context, _) = MakeContext(
            "POST", "/api/v1/grades/store/save-many", tenantId, tenantKind: "Trial");

        await middleware.InvokeAsync(context);

        Assert.Equal(1, nextCalls);
        Assert.Equal(200, context.Response.StatusCode);
    }

    // --------------------------------------------------------------- PG helpers

    [SuppressMessage(
        "Security",
        "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "Test-only migration application; SQL is the owned subscription migration text, values parameterized.")]
    private static async Task ApplyMigrationAsync(MultiSchoolFixture db, [CallerFilePath] string callerFilePath = "")
    {
        string? overridePath = Environment.GetEnvironmentVariable("PENCIL2_SUBSCRIPTION_MIGRATION_PATH");
        string sql;
        if (!string.IsNullOrWhiteSpace(overridePath))
        {
            sql = await File.ReadAllTextAsync(overridePath.Trim());
        }
        else
        {
            sql = await File.ReadAllTextAsync(FindMigrationPath(callerFilePath));
        }

        await using var connection = new NpgsqlConnection(db.RegistryAdmin);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    private static string FindMigrationPath(string callerFilePath)
    {
        string[] roots =
        [
            Path.GetDirectoryName(callerFilePath) ?? string.Empty,
            AppContext.BaseDirectory,
            Directory.GetCurrentDirectory(),
        ];
        foreach (string root in roots)
        {
            DirectoryInfo? directory = string.IsNullOrEmpty(root) ? null : new DirectoryInfo(root);
            for (int depth = 0; depth < 16 && directory is not null; depth++)
            {
                string candidate = Path.Combine(
                    directory.FullName, "dotnet", "src", "Pencil2.Server", "Tenancy", "Subscriptions",
                    "subscription-registry-migration.sql.txt");
                if (File.Exists(candidate))
                {
                    return candidate;
                }

                directory = directory.Parent;
            }
        }

        throw new FileNotFoundException("Could not locate subscription-registry-migration.sql.txt in the repository tree.");
    }

    private static async Task<Guid> InsertTenantAsync(string connectionString, string loginCodePrefix)
    {
        Guid tenantId = Guid.NewGuid();
        string suffix = Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO registry.tenants
                (tenant_id, login_code_normalized, tenant_kind, display_name, status,
                 cluster_id, database_name, credential_ref)
            VALUES (@tenant_id, @login_code, 'Trial', 'Synthetic wave9 school', 'Active',
                    @cluster_id, @database_name, 'vault://synthetic-wave9')
            """;
        command.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = tenantId });
        command.Parameters.Add(new NpgsqlParameter("login_code", NpgsqlDbType.Text) { Value = loginCodePrefix + "-" + suffix });
        command.Parameters.Add(new NpgsqlParameter("cluster_id", NpgsqlDbType.Text) { Value = "w9-" + suffix.ToLowerInvariant() });
        command.Parameters.Add(new NpgsqlParameter("database_name", NpgsqlDbType.Text) { Value = "w9_school_" + suffix.ToLowerInvariant() });
        await command.ExecuteNonQueryAsync();
        return tenantId;
    }
}
