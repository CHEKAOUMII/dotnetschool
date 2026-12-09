namespace Pencil2.Application.Auth;

/// <summary>
/// Page-level access control ported from <c>main/auth/permissions.js</c>.
/// Developer and admin bypass all checks. DB overrides from
/// <c>page_role_access</c> replace the code default for pages that have rows.
/// </summary>
public static class PageAccess
{
    private static readonly string[] AllStaff =
    {
        Roles.Principal, Roles.Supervisor, Roles.ExternalGuardian, Roles.InternalGuardian,
        Roles.AdminAssistant, Roles.EducationalSpecialist, Roles.SocialSpecialist,
        Roles.Teacher, Roles.Viewer,
    };

    private static readonly Dictionary<string, string[]> Defaults =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["index"] = AllStaff,
            ["students-list"] = AllStaff,
            ["students-files"] = AllStaff,
            ["students-register"] = new[] { Roles.Principal, Roles.Supervisor, Roles.ExternalGuardian, Roles.AdminAssistant },
            ["students-movement"] = new[] { Roles.Principal, Roles.Supervisor, Roles.ExternalGuardian, Roles.AdminAssistant },
            ["students-arrivals"] = new[] { Roles.Principal, Roles.Supervisor, Roles.ExternalGuardian, Roles.AdminAssistant },
            ["students-departures"] = new[] { Roles.Principal, Roles.Supervisor, Roles.ExternalGuardian, Roles.AdminAssistant },
            ["students-status"] = new[] { Roles.Principal, Roles.Supervisor, Roles.ExternalGuardian, Roles.AdminAssistant },
            ["students-access-codes"] = [Roles.Principal],
            ["students-orientation"] = new[] { Roles.Principal, Roles.Supervisor, Roles.ExternalGuardian, Roles.AdminAssistant, Roles.EducationalSpecialist, Roles.Viewer },
            ["student-profile-prototype"] = AllStaff,
            ["student-support"] = new[] { Roles.Principal, Roles.Supervisor, Roles.ExternalGuardian, Roles.InternalGuardian, Roles.AdminAssistant, Roles.EducationalSpecialist, Roles.SocialSpecialist, Roles.Viewer },
            ["absence-daily"] = AllStaff,
            ["absence-students"] = AllStaff,
            ["absence-weekly"] = AllStaff,
            ["absence-analytics"] = AllStaff,
            ["absence-correspondence"] = new[] { Roles.Principal, Roles.Supervisor, Roles.ExternalGuardian, Roles.InternalGuardian, Roles.AdminAssistant },
            ["school-file-request"] = new[] { Roles.Principal, Roles.Supervisor, Roles.ExternalGuardian, Roles.InternalGuardian, Roles.AdminAssistant },
            ["school-file-send"] = new[] { Roles.Principal, Roles.Supervisor, Roles.ExternalGuardian, Roles.InternalGuardian, Roles.AdminAssistant },
            ["grades-sheets"] = new[] { Roles.Principal, Roles.Supervisor, Roles.ExternalGuardian, Roles.EducationalSpecialist, Roles.Teacher, Roles.Viewer },
            ["exam-papers"] = Array.Empty<string>(),
            ["grades-results"] = new[] { Roles.Principal, Roles.Supervisor, Roles.ExternalGuardian, Roles.EducationalSpecialist, Roles.Teacher, Roles.Viewer },
            ["results-hub"] = new[] { Roles.Principal, Roles.Supervisor, Roles.ExternalGuardian, Roles.EducationalSpecialist, Roles.Teacher, Roles.Viewer },
            ["exams-schedule"] = Array.Empty<string>(),
            ["exams-rooms"] = Array.Empty<string>(),
            ["exams-proctors"] = Array.Empty<string>(),
            ["exams-tests"] = Array.Empty<string>(),
            ["teachers-list"] = new[] { Roles.Principal, Roles.Supervisor, Roles.ExternalGuardian, Roles.InternalGuardian, Roles.AdminAssistant, Roles.Viewer },
            ["inspectors"] = new[] { Roles.Principal, Roles.Supervisor, Roles.ExternalGuardian },
            ["teachers-schedule"] = new[] { Roles.Principal, Roles.Supervisor, Roles.ExternalGuardian, Roles.InternalGuardian, Roles.AdminAssistant, Roles.EducationalSpecialist, Roles.SocialSpecialist, Roles.Viewer },
            ["teachers-performance"] = new[] { Roles.Principal, Roles.Supervisor, Roles.ExternalGuardian, Roles.AdminAssistant, Roles.Viewer },
            ["teachers-absence"] = new[] { Roles.Principal, Roles.Supervisor, Roles.ExternalGuardian, Roles.InternalGuardian, Roles.AdminAssistant, Roles.EducationalSpecialist, Roles.Viewer },
            ["staff-attendance"] = new[] { Roles.Principal, Roles.Supervisor, Roles.ExternalGuardian, Roles.InternalGuardian, Roles.AdminAssistant, Roles.Viewer },
            ["staff-daily-report"] = new[] { Roles.Principal, Roles.Supervisor, Roles.ExternalGuardian, Roles.InternalGuardian, Roles.AdminAssistant, Roles.Viewer },
            ["timetable"] = AllStaff,
            ["timetable-teachers"] = new[] { Roles.Principal, Roles.Supervisor, Roles.ExternalGuardian, Roles.InternalGuardian, Roles.AdminAssistant, Roles.EducationalSpecialist, Roles.SocialSpecialist, Roles.Viewer },
            ["timetable-students"] = AllStaff,
            ["timetable-rooms"] = new[] { Roles.Principal, Roles.Supervisor, Roles.ExternalGuardian, Roles.InternalGuardian, Roles.AdminAssistant, Roles.EducationalSpecialist, Roles.SocialSpecialist, Roles.Viewer },
            ["timetable-redistribution"] = new[] { Roles.Principal, Roles.Supervisor, Roles.AdminAssistant },
            ["compensation-tracking"] = new[] { Roles.Principal, Roles.Supervisor, Roles.ExternalGuardian, Roles.AdminAssistant, Roles.Viewer },
            ["tracking-teachers-performance"] = new[] { Roles.Principal, Roles.Supervisor, Roles.ExternalGuardian, Roles.AdminAssistant, Roles.Viewer },
            ["analytics"] = new[] { Roles.Principal, Roles.Supervisor, Roles.ExternalGuardian, Roles.InternalGuardian, Roles.AdminAssistant, Roles.EducationalSpecialist, Roles.SocialSpecialist, Roles.Viewer },
            ["reports-forms"] = new[] { Roles.Principal, Roles.Supervisor, Roles.ExternalGuardian, Roles.InternalGuardian, Roles.AdminAssistant, Roles.EducationalSpecialist, Roles.SocialSpecialist },
            ["reports-certificates"] = new[] { Roles.Principal, Roles.Supervisor, Roles.ExternalGuardian, Roles.AdminAssistant },
            ["reports-semester"] = new[] { Roles.Principal, Roles.Supervisor, Roles.ExternalGuardian, Roles.AdminAssistant, Roles.EducationalSpecialist },
            ["settings-school"] = new[] { Roles.Principal, Roles.ExternalGuardian },
            ["settings-imports"] = new[] { Roles.Principal, Roles.Supervisor, Roles.ExternalGuardian },
            ["settings-users"] = new[] { Roles.Principal },
            // Task 7: reference-data edits are limited to the school principal
            // (admin/developer still bypass); keep in sync with App/Navigation.
            ["settings-defaults"] = new[] { Roles.Principal },
            ["app-admin"] = Array.Empty<string>(),
            ["settings-license"] = Array.Empty<string>(),
            ["settings-logs"] = Array.Empty<string>(),
            ["settings-sync"] = new[] { Roles.Principal, Roles.Supervisor, Roles.ExternalGuardian },
        };

    public static string NormalizePageKey(string? pageKey)
    {
        string key = (pageKey ?? string.Empty).Trim();
        if (key.EndsWith(".html", StringComparison.OrdinalIgnoreCase))
        {
            key = key[..^5];
        }

        return key.ToLowerInvariant();
    }

    /// <param name="dbOverrides">
    /// Page key → allowed roles for pages with rows in <c>page_role_access</c>.
    /// Null means defaults only (table missing during early boot).
    /// </param>
    public static IReadOnlyList<string> GetEffectivePageRoles(
        string? pageKey, IReadOnlyDictionary<string, string[]>? dbOverrides = null)
    {
        string key = NormalizePageKey(pageKey);
        if (dbOverrides is not null && dbOverrides.TryGetValue(key, out string[]? rows))
        {
            return rows;
        }

        return Defaults.TryGetValue(key, out string[]? roles) ? roles : Array.Empty<string>();
    }

    public static bool CanAccessPage(
        string? role, string? pageKey, IReadOnlyDictionary<string, string[]>? dbOverrides = null)
    {
        string r = Roles.ResolveRole(role);
        if (r == Roles.Developer || r == Roles.Admin)
        {
            return true;
        }

        string key = NormalizePageKey(pageKey);
        return GetEffectivePageRoles(key, dbOverrides).Contains(r, StringComparer.Ordinal);
    }

    public static IReadOnlyList<string> GetAllowedPages(
        string? role, IReadOnlyDictionary<string, string[]>? dbOverrides = null)
    {
        var keys = new HashSet<string>(Defaults.Keys, StringComparer.OrdinalIgnoreCase);
        if (dbOverrides is not null)
        {
            foreach (string k in dbOverrides.Keys)
            {
                keys.Add(k);
            }
        }

        string r = Roles.ResolveRole(role);
        if (r == Roles.Developer || r == Roles.Admin)
        {
            return keys.ToList();
        }

        return keys.Where(p => CanAccessPage(r, p, dbOverrides)).ToList();
    }
}
