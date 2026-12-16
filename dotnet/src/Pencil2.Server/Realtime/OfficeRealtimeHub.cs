using System.Runtime.CompilerServices;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Students;
using Pencil2.Contracts;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.Security;
using Pencil2.Server.DirectorLicensing;
using Pencil2.Server.Tenancy;
using Pencil2.Server.Tenancy.Routing;

namespace Pencil2.Server.Realtime;

/// <summary>
/// Office watch stream. Each tick delegates to <see cref="OfficeWatchGate"/>:
/// in tenant mode the tenant pinned at subscribe time is re-resolved live, its
/// access generation and destination must still match, and the session is
/// validated inside that tenant's own database before any fingerprint leaves
/// the server (T15–T17/T24). In single-school mode the gate preserves the
/// original validate-then-read behavior with no school header involved.
/// </summary>
public sealed class OfficeRealtimeHub(
    IOpaqueSessionStore sessions,
    IDbContextFactory<Pencil2DbContext> database,
    OfficeRevisionReader revisions,
    TenantRouter? tenantRouter = null,
    TenantOperationScope? tenantScope = null,
    ISchoolSessionAssignmentValidator? assignmentValidator = null) : Hub
{
    private const string Watching = "watching";
    private static readonly TimeSpan CheckInterval = TimeSpan.FromMilliseconds(750);

    private readonly OfficeWatchGate _gate = new(
        sessions,
        database,
        revisions,
        tenantRouter is null ? null : new OfficeWatchGate.TenantRouterAdapter(tenantRouter),
        tenantScope, assignmentValidator: assignmentValidator);

    public async IAsyncEnumerable<bool> Watch(OfficeWatch target,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        lock (Context.Items)
        {
            if (!Context.Items.TryAdd(Watching, true))
            {
                throw new HubException("Only one office screen can be watched per connection.");
            }
        }

        try
        {
            HttpRequest request = Context.GetHttpContext()!.Request;
            string token = request.Headers[Pencil2HttpHeaders.SessionToken].ToString();
            string year = request.Headers[Pencil2HttpHeaders.SchoolYear].ToString();
            string cycle = request.Headers[Pencil2HttpHeaders.CycleCode].ToString();
            string page = ValidateTarget(target);
            if (year != StudentValidation.RequireSchoolYear(year) || cycle.Length == 0)
            {
                throw new HubException("An academic context is required.");
            }

            string? loginCode = Context.Items.TryGetValue(TenantOfficeWatchPin.LoginCodeItemKey, out object? pinnedItem)
                ? pinnedItem as string
                : null;
            if (loginCode is null
                && TenantOfficeWatchPin.TryParseLoginCode(request.Headers, out string parsedLoginCode))
            {
                loginCode = parsedLoginCode;
            }

            TenantOfficeWatchPin? pin = null;
            string? observed = null;
            using var timer = new PeriodicTimer(CheckInterval);
            do
            {
                (string current, pin) = await _gate.TickAsync(
                    target, token, cycle, page, year, loginCode, pin, cancellationToken);
                if (current != observed)
                {
                    bool changed = observed is not null;
                    observed = current;
                    // First reconcile once, then send change hints. No fingerprint or student data leaves the server.
                    yield return changed;
                }
            } while (await timer.WaitForNextTickAsync(cancellationToken));
        }
        finally
        {
            lock (Context.Items) { Context.Items.Remove(Watching); }
        }
    }

    private static string ValidateTarget(OfficeWatch target)
    {
        static bool IsKey(string? key) => key is { Length: > 0 and <= 200 } && key == key.Trim();

        return target switch
        {
            { Screen: OfficeScreen.DailyAbsences, Date: not null, Subject: null, Semester: null }
                when IsKey(target.Section) => "absence-daily",
            { Screen: OfficeScreen.Grades, Date: null }
                when IsKey(target.Section) && IsKey(target.Subject) && IsKey(target.Semester) => "grades-sheets",
            { Screen: OfficeScreen.StudentMovements, Section: null, Date: null, Semester: null }
                => "students-movement",
            _ => throw new HubException("Invalid office watch target."),
        };
    }

    internal static bool IsPassiveRequest(HttpRequest request)
    {
        if (request.Path.StartsWithSegments(OfficeWatch.HubPath)) { return true; }
        if (request.Headers[OfficeWatch.PassiveReadHeader] != "1") { return false; }

        return HttpMethods.IsGet(request.Method)
            || (HttpMethods.IsPost(request.Method) && request.Path == "/api/v1/grades/store/list");
    }
}
