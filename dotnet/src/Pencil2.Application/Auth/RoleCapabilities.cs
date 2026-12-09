using System.Collections.Frozen;

namespace Pencil2.Application.Auth;

/// <summary>
/// The single role → capability matrix (D-RF2). Page visibility and service
/// authorization both read this table; <see cref="PageAccess"/> is kept only as
/// the Electron-parity fixture until it is retired.
/// </summary>
public static class RoleCapabilities
{
    private static readonly string[] AllStaff =
    [
        Roles.Principal, Roles.Supervisor, Roles.ExternalGuardian, Roles.InternalGuardian,
        Roles.AdminAssistant, Roles.EducationalSpecialist, Roles.SocialSpecialist,
        Roles.Teacher, Roles.Viewer,
    ];

    private static readonly string[] Register =
    [
        Roles.Principal, Roles.Supervisor, Roles.ExternalGuardian, Roles.AdminAssistant,
    ];

    private static readonly string[] Correspond =
    [
        Roles.Principal, Roles.Supervisor, Roles.ExternalGuardian, Roles.InternalGuardian,
        Roles.AdminAssistant,
    ];

    private static readonly string[] Grades =
    [
        Roles.Principal, Roles.Supervisor, Roles.ExternalGuardian,
        Roles.EducationalSpecialist, Roles.Teacher, Roles.Viewer,
    ];

    private static readonly string[] TeachersList =
    [
        Roles.Principal, Roles.Supervisor, Roles.ExternalGuardian, Roles.InternalGuardian,
        Roles.AdminAssistant, Roles.Viewer,
    ];

    private static readonly string[] StaffAttendance =
    [
        Roles.Principal, Roles.Supervisor, Roles.ExternalGuardian, Roles.InternalGuardian,
        Roles.AdminAssistant, Roles.Viewer,
    ];

    private static readonly string[] Orientation =
    [
        Roles.Principal, Roles.Supervisor, Roles.ExternalGuardian, Roles.AdminAssistant,
        Roles.EducationalSpecialist, Roles.Viewer,
    ];

    private static readonly string[] Import =
    [
        Roles.Principal, Roles.Supervisor, Roles.ExternalGuardian,
    ];

    private static readonly string[] NonViewerStaff =
    [
        Roles.Principal, Roles.Supervisor, Roles.ExternalGuardian, Roles.InternalGuardian,
        Roles.AdminAssistant, Roles.EducationalSpecialist, Roles.SocialSpecialist,
        Roles.Teacher,
    ];

    private static readonly Dictionary<string, string[]> PageDefaults =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["index"] = AllStaff,
            ["students-list"] = AllStaff,
            ["students-files"] = AllStaff,
            ["students-register"] = Register,
            ["students-movement"] = Register,
            ["students-arrivals"] = Register,
            ["students-departures"] = Register,
            ["students-status"] = Register,
            ["students-access-codes"] = [Roles.Principal],
            ["students-orientation"] = Orientation,
            ["student-profile-prototype"] = AllStaff,
            ["student-support"] =
            [
                Roles.Principal, Roles.Supervisor, Roles.ExternalGuardian, Roles.InternalGuardian,
                Roles.AdminAssistant, Roles.EducationalSpecialist, Roles.SocialSpecialist,
                Roles.Viewer,
            ],
            ["absence-daily"] = AllStaff,
            ["absence-students"] = AllStaff,
            ["absence-weekly"] = AllStaff,
            ["absence-analytics"] = AllStaff,
            ["absence-correspondence"] = Correspond,
            ["school-file-request"] = Correspond,
            ["school-file-send"] = Correspond,
            ["grades-sheets"] = Grades,
            ["periodic-grade-sheets"] = Grades,
            ["exam-paper-tracking"] =
            [
                Roles.Principal, Roles.Supervisor, Roles.ExternalGuardian, Roles.AdminAssistant,
                Roles.EducationalSpecialist, Roles.Viewer,
            ],
            ["class-council"] =
            [
                Roles.Principal, Roles.Supervisor, Roles.ExternalGuardian, Roles.AdminAssistant,
                Roles.EducationalSpecialist, Roles.Viewer,
            ],
            ["exam-papers"] = [],
            ["grades-results"] = Grades,
            ["grades-continuous-assessment-marks"] = Grades,
            ["results-hub"] = Grades,
            ["exams-schedule"] = [],
            ["exams-rooms"] = [],
            ["exams-proctors"] = [],
            ["exams-tests"] = [],
            ["teachers-list"] = TeachersList,
            ["inspectors"] =
            [
                Roles.Principal, Roles.Supervisor, Roles.ExternalGuardian,
            ],
            ["teachers-schedule"] =
            [
                Roles.Principal, Roles.Supervisor, Roles.ExternalGuardian, Roles.InternalGuardian,
                Roles.AdminAssistant, Roles.EducationalSpecialist, Roles.SocialSpecialist,
                Roles.Viewer,
            ],
            ["teachers-performance"] =
            [
                Roles.Principal, Roles.Supervisor, Roles.ExternalGuardian,
                Roles.AdminAssistant, Roles.Viewer,
            ],
            ["teachers-absence"] =
            [
                Roles.Principal, Roles.Supervisor, Roles.ExternalGuardian, Roles.InternalGuardian,
                Roles.AdminAssistant, Roles.EducationalSpecialist, Roles.Viewer,
            ],
            ["staff-attendance"] = StaffAttendance,
            ["staff-daily-report"] = StaffAttendance,
            ["staff-work-certificates"] = TeachersList,
            ["staff-minutes"] = TeachersList,
            ["timetable"] = AllStaff,
            ["timetable-teachers"] =
            [
                Roles.Principal, Roles.Supervisor, Roles.ExternalGuardian, Roles.InternalGuardian,
                Roles.AdminAssistant, Roles.EducationalSpecialist, Roles.SocialSpecialist,
                Roles.Viewer,
            ],
            ["timetable-students"] = AllStaff,
            ["timetable-rooms"] =
            [
                Roles.Principal, Roles.Supervisor, Roles.ExternalGuardian, Roles.InternalGuardian,
                Roles.AdminAssistant, Roles.EducationalSpecialist, Roles.SocialSpecialist,
                Roles.Viewer,
            ],
            ["timetable-redistribution"] =
            [
                Roles.Principal, Roles.Supervisor, Roles.AdminAssistant,
            ],
            ["compensation-tracking"] =
            [
                Roles.Principal, Roles.Supervisor, Roles.ExternalGuardian,
                Roles.AdminAssistant, Roles.Viewer,
            ],
            ["tracking-teachers-performance"] =
            [
                Roles.Principal, Roles.Supervisor, Roles.ExternalGuardian,
                Roles.AdminAssistant, Roles.Viewer,
            ],
            ["analytics"] =
            [
                Roles.Principal, Roles.Supervisor, Roles.ExternalGuardian, Roles.InternalGuardian,
                Roles.AdminAssistant, Roles.EducationalSpecialist, Roles.SocialSpecialist,
                Roles.Viewer,
            ],
            ["reports-forms"] =
            [
                Roles.Principal, Roles.Supervisor, Roles.ExternalGuardian, Roles.InternalGuardian,
                Roles.AdminAssistant, Roles.EducationalSpecialist, Roles.SocialSpecialist,
            ],
            ["reports-certificates"] = Register,
            ["reports-semester"] =
            [
                Roles.Principal, Roles.Supervisor, Roles.ExternalGuardian,
                Roles.AdminAssistant, Roles.EducationalSpecialist,
            ],
            ["settings-school"] =
            [
                Roles.Principal, Roles.ExternalGuardian,
            ],
            ["settings-imports"] = Import,
            // D-RF2b: user administration is admin-only; the principal's page
            // actions already failed under the old matrix.
            ["settings-users"] = [],
            ["settings-defaults"] =
            [
                Roles.Principal,
            ],
            ["app-admin"] = [],
            ["settings-license"] = [],
            ["settings-logs"] = [],
            ["settings-sync"] = Import,
        };

    private static readonly FrozenDictionary<string, FrozenSet<string>> PageRoles =
        PageDefaults.ToFrozenDictionary(
            pair => pair.Key,
            pair => pair.Value.ToFrozenSet(StringComparer.OrdinalIgnoreCase),
            StringComparer.OrdinalIgnoreCase);

    private static readonly string[] PageOrder = [.. PageDefaults.Keys];

    private static readonly FrozenSet<string> EmptyRoles =
        Array.Empty<string>().ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenSet<Capability> EmptyCapabilities =
        Array.Empty<Capability>().ToFrozenSet();

    private static readonly FrozenSet<Capability> EveryCapability = new[]
    {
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
        Capability.InspectorsWrite,
        Capability.ProfileWrite,
        Capability.OrientationWrite,
        Capability.OrientationApprove,
        Capability.ImportWrite,
        Capability.SchoolSettingsWrite,
        Capability.UserAdmin,
        Capability.RuleEdit,
        Capability.YearReopen,
        Capability.TimetableWrite,
    }.ToFrozenSet();

    /// <summary>Fixed write capabilities for all roles.</summary>
    public static IReadOnlySet<Capability> AllFixed => EveryCapability;

    private static readonly FrozenDictionary<string, FrozenSet<Capability>> Grants =
        BuildGrants();

    /// <summary>All page ids in the frozen matrix.</summary>
    public static IReadOnlyList<string> PageIds => PageOrder;

    /// <summary>Roles that may see a page. Empty means admin/developer only.</summary>
    public static IReadOnlySet<string> RolesForPage(string? pageId)
    {
        string key = NormalizePageId(pageId);
        return PageRoles.TryGetValue(key, out FrozenSet<string>? roles) ? roles : EmptyRoles;
    }

    public static bool CanViewPage(string? role, string? pageId)
    {
        string resolved = Roles.ResolveRole(role);
        if (IsBypassRole(resolved))
        {
            return true;
        }

        return RolesForPage(pageId).Contains(resolved);
    }

    /// <summary>
    /// Fixed write capabilities for a single role. Admin and developer receive
    /// every fixed capability; page views are evaluated separately.
    /// </summary>
    public static IReadOnlySet<Capability> CapabilitiesFor(string? role)
    {
        string resolved = Roles.ResolveRole(role);
        if (IsBypassRole(resolved))
        {
            return EveryCapability;
        }

        return Grants.TryGetValue(resolved, out FrozenSet<Capability>? capabilities)
            ? capabilities
            : EmptyCapabilities;
    }

    public static bool HasCapability(string? role, Capability capability) =>
        capability.IsPageView
            ? CanViewPage(role, capability.PageId)
            : CapabilitiesFor(role).Contains(capability);

    private static FrozenDictionary<string, FrozenSet<Capability>> BuildGrants()
    {
        var grants = new Dictionary<string, HashSet<Capability>>(StringComparer.OrdinalIgnoreCase);

        void Grant(string role, params Capability[] capabilities)
        {
            if (!grants.TryGetValue(role, out HashSet<Capability>? set))
            {
                set = [];
                grants[role] = set;
            }

            set.UnionWith(capabilities);
        }

        foreach (string role in NonViewerStaff)
        {
            Grant(role, Capability.StudentFilesWrite, Capability.AbsencesWrite, Capability.ProfileWrite, Capability.TimetableWrite);
        }

        foreach (string role in Register)
        {
            Grant(role, Capability.StudentsWrite);
        }

        foreach (string role in Correspond)
        {
            Grant(role, Capability.CorrespondenceWrite);
        }

        foreach (string role in Grades)
        {
            if (role != Roles.Viewer)
            {
                Grant(role, Capability.GradesWrite);
            }
        }

        foreach (string role in TeachersList)
        {
            if (role != Roles.Viewer)
            {
                Grant(role, Capability.TeachersWrite);
            }
        }

        foreach (string role in StaffAttendance)
        {
            if (role != Roles.Viewer)
            {
                Grant(role, Capability.StaffWrite);
            }
        }

        // InspectorsWrite (rebuild plan §4.3): granted to the roles that can open the
        // `inspectors` page (PageDefaults["inspectors"]) minus viewer — legacy write
        // rule was "everyone but viewer" on a page only these roles can open, so the
        // intersection is principal/supervisor/external-guardian. Mirrors the
        // StaffWrite grant; admin/developer keep the bypass via EveryCapability.
        foreach (string role in PageDefaults["inspectors"])
        {
            if (role != Roles.Viewer)
            {
                Grant(role, Capability.InspectorsWrite);
            }
        }

        foreach (string role in Orientation)
        {
            if (role != Roles.Viewer)
            {
                Grant(role, Capability.OrientationWrite);
            }
        }

        foreach (string role in Import)
        {
            Grant(role, Capability.ImportWrite);
        }

        Grant(Roles.Admin, Capability.SchoolSettingsWrite, Capability.UserAdmin, Capability.TeachersDelete);
        Grant(Roles.Principal, Capability.SchoolSettingsWrite, Capability.RuleEdit);
        Grant(Roles.Principal, Capability.YearReopen);
        Grant(Roles.Admin, Capability.RuleEdit);

        Grant(Roles.Principal, Capability.ExamPaperReceiptWrite, Capability.ClassCouncilReview, Capability.ClassCouncilApprove, Capability.OrientationApprove);
        Grant(Roles.Supervisor, Capability.ExamPaperReceiptWrite, Capability.ClassCouncilReview, Capability.ClassCouncilApprove, Capability.OrientationApprove);
        Grant(Roles.ExternalGuardian, Capability.ExamPaperReceiptWrite, Capability.ClassCouncilReview);
        Grant(Roles.AdminAssistant, Capability.ExamPaperReceiptWrite, Capability.ClassCouncilReview);
        Grant(Roles.EducationalSpecialist, Capability.ClassCouncilReview);

        return grants.ToFrozenDictionary(
            pair => pair.Key,
            pair => pair.Value.ToFrozenSet(),
            StringComparer.OrdinalIgnoreCase);
    }

    private static bool IsBypassRole(string resolvedRole) =>
        string.Equals(resolvedRole, Roles.Admin, StringComparison.OrdinalIgnoreCase)
        || string.Equals(resolvedRole, Roles.Developer, StringComparison.OrdinalIgnoreCase);

    private static string NormalizePageId(string? pageId)
    {
        string key = (pageId ?? string.Empty).Trim();
        if (key.EndsWith(".html", StringComparison.OrdinalIgnoreCase))
        {
            key = key[..^5];
        }

        return key.ToLowerInvariant();
    }
}
