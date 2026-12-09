// M1 Students — core entity + status vocabulary.
// Electron behavior ported from: main/repos/students.js, main/db/schema.js (students DDL).
// Sync/outbox capture (capture-port) is dropped per plan §7; soft delete + audit (F7/F15)
// replace the hard DELETEs. Base class AuditableEntity is owned by data-security-core.

using Pencil2.Domain.Common;

namespace Pencil2.Domain.Students;

/// <summary>Student status codes. Stored as TEXT, exactly the Electron slugs.</summary>
public enum StudentStatus
{
    Active,
    Dropout,
    Expelled,
    NotEnrolled,
    TransferredIn,
    /// <summary>
    /// Legacy quirk (PQ-1): Electron's movement side-effect writes status='inactive'
    /// for departure/dropout movements, although 'inactive' is NOT in VALID_STATUSES.
    /// Preserved for import parity; never settable via UI or status import.
    /// </summary>
    Inactive,
}

public static class StudentStatusCodes
{
    public const string Active = "active";
    public const string Dropout = "dropout";
    public const string Expelled = "expelled";
    public const string NotEnrolled = "not_enrolled";
    public const string TransferredIn = "transferred_in";
    public const string Inactive = "inactive";

    public static readonly IReadOnlySet<string> Valid =
        new HashSet<string> { Active, Dropout, Expelled, NotEnrolled, TransferredIn };

    public static readonly IReadOnlySet<string> NonActive =
        new HashSet<string> { Dropout, Expelled, NotEnrolled, TransferredIn };

    public static string ToCode(StudentStatus status) => status switch
    {
        StudentStatus.Active => Active,
        StudentStatus.Dropout => Dropout,
        StudentStatus.Expelled => Expelled,
        StudentStatus.NotEnrolled => NotEnrolled,
        StudentStatus.TransferredIn => TransferredIn,
        StudentStatus.Inactive => Inactive,
        _ => throw new ArgumentOutOfRangeException(nameof(status)),
    };

    public static StudentStatus Parse(string? code) => code?.Trim() switch
    {
        Active => StudentStatus.Active,
        Dropout => StudentStatus.Dropout,
        Expelled => StudentStatus.Expelled,
        NotEnrolled => StudentStatus.NotEnrolled,
        TransferredIn => StudentStatus.TransferredIn,
        Inactive => StudentStatus.Inactive,
        _ => throw new StudentValidationException($"وضعية التلميذ غير صالحة: {code}"),
    };

    public static bool IsValid(string? code) => code != null && Valid.Contains(code.Trim());
}

/// <summary>
/// Core student record. Logical unique key: (code, school_year) — modelled as a
/// partial unique index WHERE DeletedAt IS NULL (P0.18: core table, soft delete + audit).
/// Cycle scoping: every query is partitioned by CycleCode; there is no default cycle.
/// </summary>
public sealed class Student : AuditableEntity, IAudited
{
    /// <summary>Massar-style student code. Renderer alias: massar_code.</summary>
    public string Code { get; set; } = string.Empty;

    public string FullName { get; set; } = string.Empty;
    public string? FamilyName { get; set; }

    /// <summary>
    /// Step-4 search column: the step-0 <c>LookupNormalizer</c> output for
    /// <see cref="FullName"/>, stamped by repository writes. Prefix queries hit
    /// the (school_year, cycle_code, normalized_full_name) index. NULL for rows
    /// that predate the column or bypass the repository (importer raw writes);
    /// those rows miss normalized-prefix search until re-stamped.
    /// </summary>
    public string? NormalizedFullName { get; set; }

    /// <summary>
    /// <c>LookupNormalizer.Version</c> stamped alongside
    /// <see cref="NormalizedFullName"/>; NULL when unstamped. Recompute the
    /// normalized value whenever this differs from the current version.
    /// </summary>
    public int? NormalizerVersion { get; set; }

    public DateOnly? BirthDate { get; set; }
    public string BirthPlace { get; set; } = string.Empty;
    public string? Gender { get; set; }

    /// <summary>Class/section. Renderer alias: class_name.</summary>
    public string? Section { get; set; }

    public string Level { get; set; } = string.Empty;
    public string SchoolName { get; set; } = string.Empty;
    public string SchoolYear { get; set; } = string.Empty;
    public StudentStatus Status { get; set; } = StudentStatus.Active;
    public string RegistrationType { get; set; } = "new";

    /// <summary>
    /// Owning education cycle. Always resolved from the session by the caller
    /// (Electron: resolveCycleForRequest in main); a renderer-supplied cycle is
    /// ignored, not validated. Never updated by field edits.
    /// </summary>
    public string CycleCode { get; set; } = string.Empty;

    /// <summary>
    /// UTC timestamp when this annual student record was archived. Independent
    /// of <see cref="AuditableEntity.DeletedAt"/>: archived rows stay hidden from
    /// active rosters while remaining addressable for historical records and
    /// preserving the annual (code, school_year) unique identity reservation.
    /// </summary>
    public DateTime? ArchivedAt { get; set; }

    public bool IsArchived => ArchivedAt.HasValue;

    /// <summary>Fields a field-edit may touch. cycle_code and school_year are deliberately excluded.</summary>
    // --- STEP3-LEVEL-FREEZE (owned by Step 3; keep at merge): "level" removed —
    // students.level is derived from sections at read time; the column stays
    // read-only (the importer still populates it during transition).
    public static readonly IReadOnlySet<string> UpdatableFields = new HashSet<string>
    {
        "code", "full_name", "family_name", "birth_date", "birth_place", "gender",
        "section", "school_name", "status", "registration_type",
    };

    /// <summary>students:addBulk batch ceiling (Electron: 5000).</summary>
    public const int MaxBulkBatch = 5000;

    /// <summary>students:updateStatusBulk batch ceiling (Electron: 500).</summary>
    public const int MaxStatusBulkBatch = 500;
}

/// <summary>Domain validation failure; surfaced to the UI as a validation toast.</summary>
public sealed class StudentValidationException : UserFacingException
{
    public StudentValidationException(string message) : base(message) { }

    public StudentValidationException(string message, string code) : base(message) => Code = code;

    public override string? Code { get; }
}

/// <summary>SF4: Canonical domain student age calculation.</summary>
public static class StudentAge
{
    public static bool TryParseStartYear(string? schoolYear, out int startYear)
    {
        startYear = default;
        if (string.IsNullOrWhiteSpace(schoolYear))
        {
            return false;
        }

        string[] parts = schoolYear.Trim().Split('/', StringSplitOptions.TrimEntries);
        return parts.Length == 2
            && int.TryParse(parts[0], out startYear)
            && startYear is >= 1900 and <= 2999
            && int.TryParse(parts[1], out int endYear)
            && endYear == startYear + 1;
    }

    public static DateOnly ReferenceDateForSchoolYear(string schoolYear)
    {
        if (!TryParseStartYear(schoolYear, out int startYear))
        {
            throw new ArgumentException("السنة الدراسية يجب أن تكون بصيغة YYYY/YYYY.", nameof(schoolYear));
        }

        return new DateOnly(startYear, 12, 31);
    }

    /// <summary>
    /// Computes student age in full years on a given date.
    /// Accurately handles leap day birthdays (Feb 29): in a non-leap year,
    /// the birthday is considered reached on March 1.
    /// </summary>
    public static int AgeAt(DateOnly birthDate, DateOnly on)
    {
        if (birthDate > on)
        {
            return 0;
        }

        int age = on.Year - birthDate.Year;
        if (birthDate.Month > on.Month || (birthDate.Month == on.Month && birthDate.Day > on.Day))
        {
            age--;
        }

        return age;
    }
}
