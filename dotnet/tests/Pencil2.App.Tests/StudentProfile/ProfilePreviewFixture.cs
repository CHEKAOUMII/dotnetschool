using System.Windows.Documents;
using Pencil2.App.StudentProfile;
using Pencil2.App.Tests.TestSupport;
using Pencil2.Application.Auth;
using Pencil2.Application.SettingsMin;

namespace Pencil2.App.Tests.StudentProfile;

internal static class ProfilePreviewFixture
{
    internal static (FlowDocument Document, ProfilePrintPreviewFrame Frame) Render(
        StudentProfilePrintRequest request,
        IActorProvider actor)
    {
        ProfilePrintPreviewFrame frame = ProfilePrintPreviewFrame.Capture(request, actor, request.SchoolYear);
        FlowDocument document = WpfTestApp.Run(() =>
            StudentProfilePrintService.BuildDocumentFromFrozen(frame.Frozen!, SchoolIdentity.Defaults));
        return (document, frame);
    }
}
