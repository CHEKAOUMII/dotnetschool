using Pencil2.Application.Auth;
using Xunit;

namespace Pencil2.Application.Tests.Auth;

/// <summary>
/// D-RF2: one frozen role -> capability matrix. The expected sets are written
/// out here independently of <see cref="RoleCapabilities"/> so a change to the
/// production matrix has to be a deliberate test change too.
/// </summary>
public sealed class CapabilityMatrixTests
{
    private static readonly Capability[] FixedCapabilities =
    [
        Capability.StudentsWrite,
        Capability.StudentFilesWrite,
        Capability.AbsencesWrite,
        Capability.CorrespondenceWrite,
        Capability.GradesWrite,
        Capability.ExamPaperReceiptWrite,
        Capability.ClassCouncilReview,
        Capability.ClassCouncilApprove,
        Capability.TeachersWrite,
        Capability.TeachersDelete,
        Capability.StaffWrite,
        Capability.ProfileWrite,
        Capability.OrientationWrite,
        Capability.OrientationApprove,
        Capability.ImportWrite,
        Capability.SchoolSettingsWrite,
        Capability.UserAdmin,
        Capability.RuleEdit,
    ];

    private static readonly string[] AllFixedCapabilities =
    [
        "StudentsWrite", "StudentFilesWrite", "AbsencesWrite", "CorrespondenceWrite",
        "GradesWrite", "ExamPaperReceiptWrite", "ClassCouncilReview", "ClassCouncilApprove",
        "TeachersWrite", "TeachersDelete", "StaffWrite", "ProfileWrite",
        "OrientationWrite", "OrientationApprove", "ImportWrite", "SchoolSettingsWrite", "UserAdmin", "RuleEdit",
    ];

    private static readonly string[] NonViewerStaff =
    [
        "StudentFilesWrite", "AbsencesWrite", "ProfileWrite",
    ];

    private static readonly Dictionary<string, string[]> Expected =
        new(StringComparer.Ordinal)
        {
            ["admin"] = AllFixedCapabilities,
            ["developer"] = AllFixedCapabilities,
            ["principal"] =
            [
                "StudentsWrite", "StudentFilesWrite", "AbsencesWrite", "CorrespondenceWrite",
                "GradesWrite", "ExamPaperReceiptWrite", "ClassCouncilReview", "ClassCouncilApprove",
                "TeachersWrite", "StaffWrite", "ProfileWrite", "OrientationWrite", "OrientationApprove",
                "ImportWrite", "SchoolSettingsWrite", "RuleEdit",
            ],
            ["supervisor"] =
            [
                "StudentsWrite", "StudentFilesWrite", "AbsencesWrite", "CorrespondenceWrite",
                "GradesWrite", "ExamPaperReceiptWrite", "ClassCouncilReview", "ClassCouncilApprove",
                "TeachersWrite", "StaffWrite", "ProfileWrite", "OrientationWrite", "OrientationApprove",
                "ImportWrite",
            ],
            ["external-guardian"] =
            [
                "StudentsWrite", "StudentFilesWrite", "AbsencesWrite", "CorrespondenceWrite",
                "GradesWrite", "ExamPaperReceiptWrite", "ClassCouncilReview",
                "TeachersWrite", "StaffWrite", "ProfileWrite", "OrientationWrite",
                "ImportWrite",
            ],
            ["internal-guardian"] =
            [
                "StudentFilesWrite", "AbsencesWrite", "CorrespondenceWrite", "TeachersWrite",
                "StaffWrite", "ProfileWrite",
            ],
            ["admin-assistant"] =
            [
                "StudentsWrite", "StudentFilesWrite", "AbsencesWrite", "CorrespondenceWrite",
                "ExamPaperReceiptWrite", "ClassCouncilReview",
                "TeachersWrite", "StaffWrite", "ProfileWrite", "OrientationWrite",
            ],
            ["educational-specialist"] =
            [
                "StudentFilesWrite", "AbsencesWrite", "GradesWrite", "ClassCouncilReview", "ProfileWrite", "OrientationWrite",
            ],
            ["social-specialist"] = NonViewerStaff,
            ["teacher"] =
            [
                "StudentFilesWrite", "AbsencesWrite", "GradesWrite", "ProfileWrite",
            ],
            ["viewer"] = [],
            ["owner"] = [],
            [string.Empty] = [],
        };

    private static ActorContext Actor(params string[] roles) =>
        new(7, "C", new HashSet<string>(roles, StringComparer.Ordinal));

    [Fact]
    public void FrozenCapabilityMatrixMatches()
    {
        foreach ((string role, string[] expectedNames) in Expected)
        {
            HashSet<string> expected = new(expectedNames, StringComparer.Ordinal);
            foreach (Capability capability in FixedCapabilities)
            {
                bool actual = AccessPolicy.IsAllowed(Actor(role), capability);
                bool should = expected.Contains(capability.Name);
                Assert.True(
                    should == actual,
                    $"role '{role}', capability {capability.Name}: expected {should} but was {actual}");
            }
        }
    }

    [Fact]
    public void UnknownAndEmptyRolesGetNoCapabilities()
    {
        foreach (string role in new[] { string.Empty, "   ", "owner" })
        {
            foreach (Capability capability in FixedCapabilities)
            {
                Assert.False(AccessPolicy.IsAllowed(Actor(role), capability), $"{role}/{capability.Name}");
            }

            Assert.False(AccessPolicy.IsAllowed(Actor(role), Capability.PageView("students-list")));
        }

        // A viewer is a known role: no fixed capability, but page visibility
        // still follows the page matrix.
        Assert.False(AccessPolicy.IsAllowed(Actor("VIEWER"), Capability.GradesWrite));
        Assert.True(AccessPolicy.IsAllowed(Actor("VIEWER"), Capability.PageView("students-list")));
    }

    [Fact]
    public void MixedRoleSetsUnionTheirCapabilities()
    {
        Assert.True(AccessPolicy.IsAllowed(Actor("viewer", "teacher"), Capability.GradesWrite));
        Assert.False(AccessPolicy.IsAllowed(Actor("viewer", "teacher"), Capability.StudentsWrite));

        Assert.True(AccessPolicy.IsAllowed(Actor("owner", "teacher"), Capability.GradesWrite));
        Assert.False(AccessPolicy.IsAllowed(Actor("owner", "teacher"), Capability.StudentsWrite));

        Assert.True(AccessPolicy.IsAllowed(Actor("viewer", "principal"), Capability.SchoolSettingsWrite));
        Assert.True(AccessPolicy.IsAllowed(Actor("teacher", "admin"), Capability.UserAdmin));
    }

    [Fact]
    public void RoleAliasesResolveCaseInsensitivelyAndTrim()
    {
        Assert.True(AccessPolicy.IsAllowed(Actor("director"), Capability.StudentsWrite));
        Assert.True(AccessPolicy.IsAllowed(Actor(" Staff "), Capability.SchoolSettingsWrite));
        Assert.True(AccessPolicy.IsAllowed(Actor("ADMIN"), Capability.UserAdmin));
        Assert.True(AccessPolicy.IsAllowed(Actor("TeAcHeR"), Capability.GradesWrite));
        Assert.False(AccessPolicy.IsAllowed(Actor("TeAcHeR"), Capability.StudentsWrite));
    }

    [Fact]
    public void PageViewCapabilityFollowsPageVisibility()
    {
        Assert.True(AccessPolicy.IsAllowed(Actor("teacher"), Capability.PageView("students-list")));
        Assert.False(AccessPolicy.IsAllowed(Actor("teacher"), Capability.PageView("settings-users")));
        Assert.True(AccessPolicy.IsAllowed(Actor("admin"), Capability.PageView("settings-users")));
        Assert.True(AccessPolicy.IsAllowed(Actor("developer"), Capability.PageView("settings-users")));
        Assert.True(AccessPolicy.IsAllowed(Actor("principal"), Capability.PageView("settings-school")));
        Assert.False(AccessPolicy.IsAllowed(Actor("principal"), Capability.PageView("settings-users")));
        Assert.True(AccessPolicy.IsAllowed(Actor("admin"), Capability.PageView("not-a-page")));
        Assert.False(AccessPolicy.IsAllowed(Actor("principal"), Capability.PageView("not-a-page")));
        Assert.True(AccessPolicy.IsAllowed(Actor("principal"), Capability.PageView("Students-List.html")));
    }

    [Fact]
    public void PageViewIsAValueWithANormalizedPageId()
    {
        Assert.Equal(Capability.PageView("students-list"), Capability.PageView(" Students-List.html "));
        Assert.NotEqual(Capability.PageView("students-list"), Capability.PageView("students-register"));
        Assert.True(Capability.PageView("students-list").IsPageView);
        Assert.False(Capability.StudentsWrite.IsPageView);
        Assert.Equal("PageView(students-list)", Capability.PageView("Students-List.html").ToString());
    }

    [Fact]
    public void RequireReportsForbiddenForAMissingCapability()
    {
        AuthorizationException error = Assert.Throws<AuthorizationException>(
            () => AccessPolicy.Require(Actor("viewer"), Capability.GradesWrite));
        Assert.Equal(AuthorizationErrorCodes.Forbidden, error.Code);
    }
}
