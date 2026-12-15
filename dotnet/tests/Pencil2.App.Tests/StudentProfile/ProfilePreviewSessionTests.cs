using System.Windows.Documents;
using Pencil2.App.StudentProfile;
using Pencil2.App.Tests.TestSupport;
using Pencil2.Application.Auth;
using Pencil2.Application.Profile;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Students;
using Pencil2.Domain.Grading;
using Xunit;

namespace Pencil2.App.Tests.StudentProfile;

[Collection(WpfUiCollectionDefinition.Name)]
public sealed class ProfilePreviewSessionTests
{
    private sealed class Actor : ICorrectionSession
    {
        public ActorContext Current => LoggedOut
            ? throw new AuthorizationException(AuthorizationErrorCodes.AuthRequired, "Signed out") : Identity;
        public ActorContext Identity { get; set; } = new(7, CycleCodes.Qualifiant, new HashSet<string> { Roles.Directeur });
        public bool LoggedOut { get; set; }
        public CorrectionSessionStamp CorrectionStamp { get; set; } = new(1, 1, "2025/2026");
    }
    private sealed class DeferredIdentity : ISchoolIdentityStore
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<SchoolIdentity> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<SchoolIdentity> GetAsync(CancellationToken ct = default)
        {
            Started.SetResult();
            return Completion.Task;
        }
        public Task SaveAsync(SchoolIdentity identity, CancellationToken ct = default) => throw new NotSupportedException();
    }
    private static StudentProfilePrintRequest Request(Dictionary<string, double> averages)
    {
        var student = new StudentDto(1, "S1", "Synthetic Student", null, null, "", null,
            "A", "1", "School", "2025/2026", "active", "new", CycleCodes.Qualifiant);
        var profile = new StudentProfileDto(student, true, null, [], averages, true, false, true,
            0, 0, [], true, [], true);
        return new(profile, "2025/2026", new Dictionary<string, string>(), null, null, false);
    }

    [Theory]
    [InlineData("context")]
    [InlineData("login")]
    [InlineData("role")]
    [InlineData("logout")]
    public async Task IdentityAwaitCannotShowAPreviewFromAnInvalidatedSession(string change)
    {
        var actor = new Actor();
        var identity = new DeferredIdentity();
        var service = new StudentProfilePrintService(identity, actor: actor);
        var preparing = WpfTestApp.Run(() => service.PreparePreviewAsync(Request(new() { ["Math"] = 14 }), CancellationToken.None));
        await identity.Started.Task;
        switch (change)
        {
            case "context": actor.CorrectionStamp = new(1, 3, "2025/2026"); break;
            case "login": actor.CorrectionStamp = new(2, 1, "2025/2026"); break;
            case "role": actor.Identity = new(7, CycleCodes.Qualifiant, new HashSet<string> { Roles.Specialiste }); break;
            case "logout": actor.LoggedOut = true; break;
        }
        identity.Completion.SetResult(SchoolIdentity.Defaults);
        await Assert.ThrowsAsync<InvalidOperationException>(() => preparing);
    }

    [Fact]
    public async Task DisplayedGradesAndEvidenceUseTheSameContentFrozenBeforeTheAwait()
    {
        var actor = new Actor();
        var identity = new DeferredIdentity();
        var source = new Dictionary<string, double> { ["Math"] = 14 };
        var service = new StudentProfilePrintService(identity, actor: actor);
        var preparing = WpfTestApp.Run(() => service.PreparePreviewAsync(Request(source), CancellationToken.None));
        await identity.Started.Task;
        source["Math"] = 99.25;
        identity.Completion.SetResult(SchoolIdentity.Defaults);
        var prepared = await preparing;
        Assert.Equal(14, prepared.Frame.AcademicSnapshot!.SubjectAverages["Math"]);
        string text = WpfTestApp.Run(() => new TextRange(prepared.Document.ContentStart, prepared.Document.ContentEnd).Text);
        Assert.Contains("Math", text, StringComparison.Ordinal);
        Assert.Contains("14", text, StringComparison.Ordinal);
        Assert.DoesNotContain("99", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PreviewRejectsDocumentYearThatDoesNotDescribeTheStudentData()
    {
        var actor = new Actor();
        var identity = new DeferredIdentity();
        var service = new StudentProfilePrintService(identity, actor: actor);
        StudentProfilePrintRequest wrongYear = Request(new() { ["Math"] = 14 }) with { SchoolYear = "2024/2025" };

        Task<(System.Windows.Documents.FlowDocument Document, ProfilePrintPreviewFrame Frame)> preparing =
            WpfTestApp.Run(() => service.PreparePreviewAsync(wrongYear, CancellationToken.None));

        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(() => preparing);
        Assert.Contains("لا تطابق سنة بيانات", error.Message, StringComparison.Ordinal);
        Assert.False(identity.Started.Task.IsCompleted);
    }

    [Fact]
    public async Task PreviewRejectsStudentCycleOutsideTheAuthenticatedCycle()
    {
        var actor = new Actor
        {
            Identity = new(7, CycleCodes.Collegial, new HashSet<string> { Roles.Directeur }),
        };
        var identity = new DeferredIdentity();
        var service = new StudentProfilePrintService(identity, actor: actor);

        Task<(System.Windows.Documents.FlowDocument Document, ProfilePrintPreviewFrame Frame)> preparing =
            WpfTestApp.Run(() => service.PreparePreviewAsync(Request(new() { ["Math"] = 14 }), CancellationToken.None));

        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(() => preparing);
        Assert.Contains("السلك التعليمي للتلميذ", error.Message, StringComparison.Ordinal);
        Assert.False(identity.Started.Task.IsCompleted);
    }
}
