using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.Time.Testing;
using Pencil2.App.InputProtection;
using Pencil2.App.Services;
using Pencil2.App.Services.Pilot;
using Pencil2.Application.Auth;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Grading;
using Xunit;

namespace Pencil2.App.Tests.InputProtection;

/// <summary>
/// Spec §4.1 adoption rehearsal (synthetic data only): a draft sealed before adoption
/// under the legacy single-school <c>InputProtection:InstitutionId</c> must restore
/// after adoption only when that legacy id is preserved as the permanent tenant id.
/// The same user id and target in another school must never open it. Acceptance T14.
/// </summary>
/// <remarks>Draft keys use the server formula. TenantDraftAccessTests covers the endpoint.</remarks>
public sealed class SchoolAdoptionDraftTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 13, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid LegacyInstitutionId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid TenantBId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid RemintedTenantId = Guid.Parse("44444444-4444-4444-4444-444444444444");
    private static readonly Guid DeploymentId = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly byte[] MasterKey = CreateMasterKey();
    private const long UserId = 1;

    private static readonly DraftTarget Target = new(
        "grades-sheets", CycleCodes.Collegial, "2026/2027", "1APIC-1", null, "MATH", "1");

    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory();
    private readonly FakeTimeProvider _clock = new(Now);

    public void Dispose() => _root.Delete(true);

    private static byte[] CreateMasterKey()
    {
        byte[] key = new byte[32];
        Array.Fill(key, (byte)0x5A);
        return key;
    }

    // Server-side minting formula (DraftAccessEndpoint.cs:112-113): the institution
    // segment is the verified tenant id in multi-school hosting, or the configured
    // legacy InstitutionId in single-school hosting.
    private static DraftAccessResponse MintAccess(Guid institution)
    {
        byte[] key = HMACSHA256.HashData(MasterKey, JsonSerializer.SerializeToUtf8Bytes(
            new { purpose = "nibras-draft-v1", deployment = DeploymentId, institution, user = UserId, target = Target }));
        return new DraftAccessResponse(
            UserId, DeploymentId.ToString("N"), institution.ToString("N"), key, DraftOutcome.Unknown);
    }

    // Seals a Format=1 draft independently of today's writer, exactly as the
    // pre-adoption client/server pair did (DraftFile.cs:31-35 scope derivation).
    private void WriteLegacyDraft(DraftAccessResponse access, string working)
    {
        byte[] scope = JsonSerializer.SerializeToUtf8Bytes(new
            { access.Deployment, access.Institution, access.UserId, target = Target });
        byte[] key = HMACSHA256.HashData(access.Key, scope);
        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(new
        {
            Format = 1,
            Revision = 1,
            Edited = Now.AddDays(-1),
            Working = working,
            Pending = (object?)null,
        });
        string path = Path.Combine(_root.FullName, Convert.ToHexString(SHA256.HashData(scope)) + ".draft");
        File.WriteAllBytes(path, ProtectedData.Protect(payload, key, DataProtectionScope.CurrentUser));
    }

    [Fact]
    public void PreAdoptionDraftRestoresAfterAdoptionWhenInstitutionIdIsPreservedAsTenantId()
    {
        DraftAccessResponse legacyAccess = MintAccess(LegacyInstitutionId);
        WriteLegacyDraft(legacyAccess, "synthetic-pre-adoption-draft");

        // §4.1: adoption pins the permanent TenantId to the legacy InstitutionId, so
        // the server mints the identical key and the real DraftFile path restores.
        DraftAccessResponse adoptedAccess = MintAccess(LegacyInstitutionId);
        Assert.Equal(legacyAccess.Institution, adoptedAccess.Institution);
        Assert.Equal(legacyAccess.Key, adoptedAccess.Key);

        using DraftFile<string> file = new(_root.FullName, adoptedAccess, Target);
        Assert.True(file.Matches(adoptedAccess, Target));
        DraftSnapshot<string> restored = Assert.IsType<DraftSnapshot<string>>(file.Read());
        Assert.Equal(1, restored.Format);
        Assert.Equal("synthetic-pre-adoption-draft", restored.Working);
    }

    [Fact]
    public void PreAdoptionDraftDoesNotOpenUnderAnotherSchoolOrRemintedInstitution()
    {
        DraftAccessResponse legacyAccess = MintAccess(LegacyInstitutionId);
        WriteLegacyDraft(legacyAccess, "synthetic-pre-adoption-draft");

        // Same deployment, master key, user id and target — only the institution differs.
        DraftAccessResponse schoolBAccess = MintAccess(TenantBId);
        Assert.NotEqual(legacyAccess.Key, schoolBAccess.Key);

        using DraftFile<string> fileA = new(_root.FullName, legacyAccess, Target);
        Assert.False(fileA.Matches(schoolBAccess, Target));

        using (DraftFile<string> fileB = new(_root.FullName, schoolBAccess, Target))
        {
            Assert.Null(fileB.Read());
            Assert.True(fileB.Commit(1, new DraftSnapshot<string>(1, 1, Now.AddDays(-1), "synthetic-school-b-draft", null)));
        }

        // If adoption instead remints a new permanent id, the old draft is orphaned
        // (never opened, never mixed) rather than restored.
        DraftAccessResponse remintedAccess = MintAccess(RemintedTenantId);
        Assert.False(fileA.Matches(remintedAccess, Target));
        using DraftFile<string> reminted = new(_root.FullName, remintedAccess, Target);
        Assert.Null(reminted.Read());

        Assert.Equal("synthetic-pre-adoption-draft", fileA.Read()?.Working);
        Assert.Equal(2, _root.GetFiles("*.draft").Length);
    }

    [Fact]
    public async Task ClientRestoresPreAdoptionDraftWhenServerInstitutionMatchesPinnedTenant()
    {
        WriteLegacyDraft(MintAccess(LegacyInstitutionId), "synthetic-pre-adoption-draft");

        using HttpClient http = new(new DraftAccessHandler(MintAccess(LegacyInstitutionId)))
            { BaseAddress = new Uri("https://staging.example.test/") };
        using PilotSessionState pilot = SignIn(http, LegacyInstitutionId, "DEMO-A");
        DraftSnapshot<string>? restored = null;
        using DraftSession<string> draft = DraftSession<string>.Create(
            pilot, Target, () => "unused-current-value", _ => { },
            new DraftTests.Dialogs(), new ResxLocalizer(), _clock);

        await draft.OpenAsync((snapshot, _) =>
        {
            restored = snapshot;
            return Task.FromResult(true);
        }, () => false, default);

        Assert.Equal("synthetic-pre-adoption-draft", restored?.Working);
        Assert.Empty(_root.GetFiles("*.draft"));
    }

    [Fact]
    public async Task ClientRejectsDraftAccessMintedForAnotherSchool()
    {
        WriteLegacyDraft(MintAccess(LegacyInstitutionId), "synthetic-pre-adoption-draft");

        // Session is pinned to school A, but every minted access carries school B's
        // institution: DraftSession.Create must refuse before any file is opened.
        using HttpClient http = new(new DraftAccessHandler(MintAccess(TenantBId)))
            { BaseAddress = new Uri("https://staging.example.test/") };
        using PilotSessionState pilot = SignIn(http, LegacyInstitutionId, "DEMO-A");
        string? status = null;
        DraftSnapshot<string>? restored = null;
        using DraftSession<string> draft = DraftSession<string>.Create(
            pilot, Target, () => "unused-current-value", message => { status = message; },
            new DraftTests.Dialogs(), new ResxLocalizer(), _clock);

        await draft.OpenAsync((snapshot, _) =>
        {
            restored = snapshot;
            return Task.FromResult(true);
        }, () => false, default);

        Assert.Null(restored);
        Assert.False(draft.Durable);
        Assert.Contains("الذاكرة", status);
        Assert.Single(_root.GetFiles("*.draft"));
        using DraftFile<string> stillThere = new(_root.FullName, MintAccess(LegacyInstitutionId), Target);
        Assert.Equal("synthetic-pre-adoption-draft", stillThere.Read()?.Working);
    }

    private PilotSessionState SignIn(HttpClient http, Guid tenantId, string schoolCode)
    {
        var sessionInfo = new SessionInfoDto(
            UserId, "directeur", null, Roles.Directeur, false,
            [CycleCodes.Collegial], "2026/2027", 1)
        {
            School = new SchoolSessionIdentity(tenantId, schoolCode, 1),
        };
        var pilot = new PilotSessionState(
            new ServerPilotOptions(Enabled: true) { TenantRoutingEnabled = true },
            new SessionContext(),
            _ => new Pencil2HttpPilotClient(http),
            _clock)
        { DraftDirectory = _root.FullName };
        pilot.CompleteLoginAsync(http.BaseAddress!, new LoginResponse("synthetic-token", Now.AddHours(8), sessionInfo), schoolCode);
        pilot.SyncDestination(CycleCodes.Collegial, "2026/2027");
        return pilot;
    }

    private sealed class DraftAccessHandler(DraftAccessResponse access) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal("/api/v1/drafts/access", request.RequestUri?.AbsolutePath);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(access),
            });
        }
    }
}
