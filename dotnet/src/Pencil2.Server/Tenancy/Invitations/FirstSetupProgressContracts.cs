namespace Pencil2.Server.Tenancy.Invitations;

/// <summary>
/// Server mirror of the desktop first-setup progress wire
/// (<c>FirstSetupProgressHttpStore.FirstSetupProgressWire</c> in Pencil2.App).
/// Property names and step names are intentionally identical so the web-default
/// JSON names match the client contract byte-for-byte at the field level:
/// <c>GET/PUT api/v1/auth/invitations/first-setup/progress</c> with the school
/// selected only by the exactly-one normalized <c>X-School-Code</c> header.
/// The payload carries no secret (no invitation token, password or session):
/// document-identity text, the chosen school year/cycles, team full/user names
/// with operation ids, and the recorded operation ids. The activation
/// operation id inside <see cref="RecordedOperationIds"/> is the pre-session
/// proof binding described on <see cref="DbFirstSetupProgressStore"/>.
/// </summary>
public sealed record FirstSetupProgressWire(
    Guid TenantId,
    string LoginCode,
    string CurrentStep,
    IReadOnlyList<string> CompletedSteps,
    IReadOnlyList<string> RecordedOperationIds,
    bool ImportDeferred,
    IReadOnlyList<FirstSetupProgressWireTeamMember> TeamMembers,
    string DocumentAcademy,
    string DocumentDirectorate,
    string DocumentSchoolName,
    string DocumentCommune,
    string DocumentDirectorName,
    string CurrentSchoolYear,
    IReadOnlyList<string> SelectedCycleCodes,
    DateTimeOffset UpdatedAtUtc);

/// <summary>One recorded team member on the wire. No password by construction.</summary>
public sealed record FirstSetupProgressWireTeamMember(string FullName, string UserName, string Role, string OperationId);

/// <summary>Stable error codes for the first-setup progress endpoints.</summary>
public static class FirstSetupProgressErrorCodes
{
    /// <summary>Request tenant/login code does not match the header-resolved school, or the stored pin differs. Stored progress stands unchanged.</summary>
    public const string SchoolMismatch = "FIRST_SETUP_SCHOOL_MISMATCH";

    /// <summary>Optimistic-concurrency failure: the supplied If-Match revision is stale. Stored progress stands unchanged.</summary>
    public const string ProgressConflict = "FIRST_SETUP_PROGRESS_CONFLICT";

    /// <summary>The caller is not the activated directeur of this school (no activation proof / session approval).</summary>
    public const string Forbidden = "FIRST_SETUP_PROGRESS_FORBIDDEN";

    /// <summary>No progress stored for this school yet.</summary>
    public const string NotFound = "FIRST_SETUP_PROGRESS_NOT_FOUND";

    /// <summary>Malformed wire shape, bounds violation or unparseable request fields.</summary>
    public const string InvalidProgress = "FIRST_SETUP_INVALID_PROGRESS";

    /// <summary>The progress store or its school destination is not available; fail closed.</summary>
    public const string Unavailable = "FIRST_SETUP_PROGRESS_UNAVAILABLE";
}

/// <summary>
/// The closed set of wizard step names on the wire (mirrors the desktop
/// <c>FirstSetupStep</c> enum). Unknown names are rejected fail-closed so a
/// newer/foreign payload can never be applied by an older wizard.
/// </summary>
public static class FirstSetupProgressSteps
{
    public const string VerifyAndActivate = "VerifyAndActivate";
    public const string DocumentIdentity = "DocumentIdentity";
    public const string CalendarAndCycles = "CalendarAndCycles";
    public const string Team = "Team";
    public const string Import = "Import";
    public const string FinalVerification = "FinalVerification";
    public const string Completed = "Completed";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal)
    {
        VerifyAndActivate,
        DocumentIdentity,
        CalendarAndCycles,
        Team,
        Import,
        FinalVerification,
        Completed,
    };
}
