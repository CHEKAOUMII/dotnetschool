namespace Pencil2.Application.Auth;

/// <summary>
/// One authorization capability. A C# enum cannot carry the page id needed by
/// <see cref="PageView"/>, so this is a readonly record struct: fixed write
/// capabilities are static instances and page visibility is a value created by
/// the factory. Equality is structural, which lets the role matrix store
/// capabilities without a separate key type.
/// </summary>
public readonly record struct Capability
{
    private Capability(string name, string? pageId)
    {
        Name = name;
        PageId = pageId;
    }

    public string Name { get; } = string.Empty;

    /// <summary>Normalized page id for <see cref="PageView"/>; null for write capabilities.</summary>
    public string? PageId { get; }

    public bool IsPageView => PageId is not null;

    public static Capability StudentsWrite { get; } = new(nameof(StudentsWrite), null);

    public static Capability StudentFilesWrite { get; } = new(nameof(StudentFilesWrite), null);

    public static Capability AbsencesWrite { get; } = new(nameof(AbsencesWrite), null);

    /// <summary>Creating, editing and marking parent absence letters as printed, singly or in
    /// batches. Held by every role that keeps parent-letter access, including the Spécialiste,
    /// who does not hold <see cref="CorrespondenceWrite"/>.</summary>
    public static Capability AbsenceLettersWrite { get; } = new(nameof(AbsenceLettersWrite), null);

    public static Capability CorrespondenceWrite { get; } = new(nameof(CorrespondenceWrite), null);

    public static Capability GradesWrite { get; } = new(nameof(GradesWrite), null);

    public static Capability ExamPaperReceiptWrite { get; } = new(nameof(ExamPaperReceiptWrite), null);

    public static Capability ClassCouncilReview { get; } = new(nameof(ClassCouncilReview), null);

    public static Capability ClassCouncilApprove { get; } = new(nameof(ClassCouncilApprove), null);

    public static Capability TeachersWrite { get; } = new(nameof(TeachersWrite), null);

    public static Capability TeachersDelete { get; } = new(nameof(TeachersDelete), null);

    public static Capability StaffWrite { get; } = new(nameof(StaffWrite), null);

    /// <summary>Timetable modifications and validated saves (Ticket 03).</summary>
    public static Capability TimetableWrite { get; } = new(nameof(TimetableWrite), null);

    /// <summary>Inspectors page writes (add/update/delete). Granted to the roles that can
    /// open the page: Directeur, Censeur and Surveillant.</summary>
    public static Capability InspectorsWrite { get; } = new(nameof(InspectorsWrite), null);

    public static Capability ProfileWrite { get; } = new(nameof(ProfileWrite), null);

    public static Capability OrientationWrite { get; } = new(nameof(OrientationWrite), null);

    public static Capability OrientationApprove { get; } = new(nameof(OrientationApprove), null);

    public static Capability ImportWrite { get; } = new(nameof(ImportWrite), null);

    public static Capability SchoolSettingsWrite { get; } = new(nameof(SchoolSettingsWrite), null);

    public static Capability UserAdmin { get; } = new(nameof(UserAdmin), null);

    public static Capability RuleEdit { get; } = new(nameof(RuleEdit), null);

    /// <summary>School-year close and reopen (D-SA1). Granted to the Directeur.</summary>
    public static Capability YearReopen { get; } = new(nameof(YearReopen), null);

    /// <summary>Visibility of one page. The id is trimmed, lower-cased and .html is stripped.</summary>
    public static Capability PageView(string pageId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pageId);
        string normalized = pageId.Trim();
        if (normalized.EndsWith(".html", StringComparison.OrdinalIgnoreCase))
        {
            normalized = normalized[..^5];
        }

        return new Capability(nameof(PageView), normalized.ToLowerInvariant());
    }

    public override string ToString() =>
        IsPageView ? $"{nameof(PageView)}({PageId})" : Name;
}
