// ============================================================================
// WAVE 11 — TRACK 5 DRAFT (client side). Prepared in
// .scratch/multi-school/wave-11/agent-5/drafts/. NOT COMPILED. NOT RUN.
//
// Coordinator merge instructions (after Wave 10 delivered/frozen):
//   1. Copy to dotnet/tests/Pencil2.App.Tests/Pilot/PilotSessionStateTwoSchoolDraftTests.cs
//      (adjust namespace/usings to the App.Tests conventions on the frozen tree;
//      the stub pattern to reuse is TenantDocumentIsolationTests.cs ~:269,
//      i.e. `new PilotSessionState(options, new SessionContext(), _ => stub)`).
//   2. Transport decision (report P1-3): EITHER (preferred for this draft)
//      inject the handler below through PilotSessionState's clientFactory
//      (PilotSessionState.cs:45-49) — no socket, no origin authorization —
//      OR run a real Kestrel loopback host in Pencil2.Server.Tests and set
//      ServerPilotOptions(AllowInsecureLoopbackHttp: true) in a DEBUG test
//      build only. Never edit shipped appsettings.json.
//   3. Replace every TODO(merge) by capturing real LoginResponse/GetMe JSON
//      from the lab server (SyntheticSchoolHost) — do not hand-invent shapes.
//   4. Run: dotnet test dotnet/tests/Pencil2.App.Tests --filter "FullyQualifiedName~Wave11PilotTwoSchool"
//
// Scenario (spec T15/T28 client side, catalogue E2E-06/E2E-07):
//   same PilotSessionState: login A -> scoped read/write -> sign out ->
//   login B -> every request carries DEMO-B only -> a late A response after
//   the switch is discarded and never paints B's screens.
// ============================================================================

using System.Net;
using System.Text;
using Pencil2.App.Services;
using Pencil2.App.Services.Pilot;
using Xunit;

namespace Pencil2.App.Tests.Pilot;

public sealed class PilotSessionStateTwoSchoolDraftTests
{
    // Records (code, token) per request so the test can prove which school
    // each outbound call was routed to. Returns canned school-specific JSON.
    private sealed class RoutingStubHandler : HttpMessageHandler
    {
        public List<(string? Code, string? Token, string Path)> Seen { get; } = [];

        // TODO(merge): delay latch for the late-response step (E2E-07):
        // hold the FIRST /me response for school A until ReleaseLateA().

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken ct)
        {
            string? code = request.Headers.TryGetValues("X-School-Code", out var v)
                ? v.FirstOrDefault() : null;
            string? token = request.Headers.TryGetValues("X-Session-Token", out var t)
                ? t.FirstOrDefault() : null;
            Seen.Add((code, token, request.RequestUri!.AbsolutePath));

            // TODO(merge): canned bodies captured from the lab server per code:
            //   POST /api/v1/auth/login  -> LoginResponse JSON (token-A / token-B,
            //                               Session.School = DEMO-A / DEMO-B)
            //   GET  /api/v1/auth/me     -> same school identity, per code
            //   POST /api/v1/auth/logout -> 200
            // Anything unmatched must FAIL LOUDLY (500 with a marker), never
            // fall back to the other school's payload.
            string body = request.RequestUri.AbsolutePath switch
            {
                "/api/v1/auth/login" => code == "DEMO-A" ? "{/*TODO token-A*/}" : "{/*TODO token-B*/}",
                "/api/v1/auth/me" => code == "DEMO-A" ? "{/*TODO me-A*/}" : "{/*TODO me-B*/}",
                "/api/v1/auth/logout" => "{}",
                _ => "{\"error\":\"wave11-stub-unmatched\"}",
            };
            var response = new HttpResponseMessage(
                body.Contains("wave11-stub-unmatched") ? HttpStatusCode.InternalServerError : HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            };
            return Task.FromResult(response);
        }
    }

    private static PilotSessionState NewState(RoutingStubHandler handler)
    {
        var options = new ServerPilotOptions(
            Enabled: true,
            BaseUrl: "http://127.0.0.1:1", // never dialed: handler is injected below
            AllowInsecureLoopbackHttp: true)
        {
            TenantRoutingEnabled = true,   // test-only; shipped default stays false
        };
        // TODO(merge): wire clientFactory to a real Pencil2HttpPilotClient over
        // `handler` (see TenantDocumentIsolationTests stub usage). The state
        // must be the REAL PilotSessionState — only transport is stubbed.
        throw new NotImplementedException("TODO(merge): clientFactory wiring");
    }

    [Fact]
    public async Task Wave11PilotTwoSchool_SwitchSchoolOnSameStateScopesEveryCall()
    {
        var handler = new RoutingStubHandler();
        using var state = NewState(handler); // TODO(merge): state type/disposal
        var uri = new Uri("http://127.0.0.1:1");

        await state.LoginAsync(uri, "directeur", "Synthetic-W11-A!", schoolCode: "DEMO-A");
        Assert.Equal("DEMO-A", state.School?.LoginCode);
        PilotSessionState.RequestScope scopeA = state.CaptureScope();
        Assert.Equal("DEMO-A", scopeA.Client.SchoolCode);

        await state.LogoutAsync(); // TODO(merge): exact sign-out API on frozen tree
        await state.LoginAsync(uri, "directeur", "Synthetic-W11-B!", schoolCode: "DEMO-B");
        Assert.Equal("DEMO-B", state.School?.LoginCode);

        // Every call after the switch carries DEMO-B + token-B; nothing DEMO-A.
        Assert.DoesNotContain(handler.Seen.Skip(2), hit => hit.Code == "DEMO-A");
        Assert.All(handler.Seen.Skip(2), hit => Assert.Equal("DEMO-B", hit.Code));
    }

    [Fact]
    public async Task Wave11PilotTwoSchool_LateResponseFromPreviousSchoolIsDiscarded()
    {
        // E2E-07 skeleton: start a slow /me under A (latched in the stub),
        // sign out + sign in B, release the A response, then assert state
        // still describes B and no A payload was applied.
        // TODO(merge): implement with the handler latch + state epoch checks
        // (PilotSessionState session epoch / RequestScope identity on frozen tree).
        await Task.CompletedTask;
        Assert.Fail("TODO(merge): implement late-response latch");
    }
}
