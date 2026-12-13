using System.Runtime.CompilerServices;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Auth;
using Pencil2.Application.Students;
using Pencil2.Contracts;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.Security;

namespace Pencil2.Server.Realtime;

public sealed class OfficeRealtimeHub(
    IOpaqueSessionStore sessions,
    IDbContextFactory<Pencil2DbContext> database,
    OfficeRevisionReader revisions) : Hub
{
    private const string Watching = "watching";
    private static readonly TimeSpan CheckInterval = TimeSpan.FromMilliseconds(750);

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

            await RequireAccessAsync(token, cycle, page, cancellationToken);
            string? observed = null;
            using var timer = new PeriodicTimer(CheckInterval);
            do
            {
                string current = await revisions.ReadAsync(target, year, cycle, cancellationToken);
                await RequireAccessAsync(token, cycle, page, cancellationToken);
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

    private async Task RequireAccessAsync(string token, string cycle, string page, CancellationToken ct)
    {
        OpaqueSessionRecord? session = await sessions.ValidateWithoutTouchAsync(token, ct);
        if (session is not null)
        {
            var live = await ServerContextMiddleware.RefreshLiveAuthorizationAsync(database, session, ct);
            if (live.Session is { } user && user.AllowedCycles.Contains(cycle, StringComparer.Ordinal)
                && RoleCapabilities.CanViewPage(user.Role, page))
            {
                return;
            }
        }

        throw new HubException("Office watch access expired.");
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
            { Screen: OfficeScreen.StudentMovements, Section: null, Date: null, Subject: null, Semester: null }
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
